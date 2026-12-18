module MeasurementHost.LockTests

open System
open System.IO
open System.Reflection
open Xunit

// GH-164 AC-9: unverified host policy cannot create or acquire a lock.
[<Fact>]
let ``unverified policy refuses without creating a file`` () =
    let path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    let provider = Assembly.Load("MeasurementHost").GetType("MeasurementHost.FormalLock+RefusingLockProvider")
    Assert.NotNull(provider)
    let instance = Activator.CreateInstance(provider)
    let acquire = provider.GetMethod("Acquire")
    let error = Assert.Throws<TargetInvocationException>(fun () -> acquire.Invoke(instance, [| box path |]) |> ignore)
    Assert.IsType<NotSupportedException>(error.InnerException) |> ignore
    Assert.False(File.Exists(path))
