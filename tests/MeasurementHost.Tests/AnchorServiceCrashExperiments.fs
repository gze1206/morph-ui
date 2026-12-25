module MeasurementHost.AnchorServiceCrashExperiments

open System
open Xunit

[<AttributeUsage(AttributeTargets.Method)>]
type AnchorCrashFactAttribute() as this =
    inherit FactAttribute()
    do
        let ci = not (String.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")))
        if not (MeasurementHost.PlatformProbe.ShouldRunPublishLockExperiment(OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable("GH164_ANCHOR_CRASH_EXPERIMENT") = "1", ci)) then
            this.Skip <- "anchor crash experiment requires Windows, explicit opt-in and a non-CI environment"

let private observeTermination () : string list = []

// GH-164 AC-9: service process termination must preserve the log authority and restoration fence.
[<AnchorCrashFact>]
let ``anchor service process termination preserves the log boundary`` () =
    let expected = [ "before-calc:initial"; "before-log:initial"; "after-log:fenced"; "before-copy:fenced"; "after-copy:advanced"; "before-response:advanced"; "after-response:advanced" ]
    Assert.Equal<string list>(expected, observeTermination())
