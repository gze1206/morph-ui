namespace MeasurementHost

open System
open System.IO
open System.Threading
open System.Threading.Tasks

/// Isolated experiments only; these observations do not authorize a host.
type PlatformProbe =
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
