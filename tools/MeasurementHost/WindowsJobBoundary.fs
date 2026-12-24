module MeasurementHost.WindowsJobBoundary

open System
open System.Collections.Generic
open MeasurementHost.CollectionAdapter
open MeasurementHost.WindowsJobNative

// Explicitly constructed only; defaultBoundary remains the refusing implementation.
type Boundary() =
    interface IIsolationBoundary with
        member _.Method = WindowsJob
        member _.JobHandle = RunnerOnlyKillOnClose
        member _.Launch spec =
            if not (OperatingSystem.IsWindowsVersionAtLeast(10)) then NotStarted IsolationUnsupported
            else
                try
                    let environment = spec.Environment |> List.map (fun (key, value) -> KeyValuePair(key, value)) |> List.toArray
                    let child = JobChild.Start(spec.Executable, List.toArray spec.Arguments, spec.WorkingDirectory, environment)
                    Started {
                        new IChild with
                            member _.Stdout = child.Stdout
                            member _.Stderr = child.Stderr
                            member _.WaitForExit milliseconds = child.WaitForExit milliseconds
                            member _.ExitCode = child.ExitCode
                            member _.TerminateScope() = if child.TerminateScope() then Confirmed else Unverified
                            member _.ReleaseScope() = child.ReleaseScope() }
                with _ -> IsolationLost
