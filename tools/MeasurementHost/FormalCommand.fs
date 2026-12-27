module MeasurementHost.FormalCommand

open System
open MeasurementHost.CollectionAdapter
open MeasurementHost.FormalAttempt
open MeasurementHost.FormalRun
open MeasurementHost.ProtectedAnchorBoundary

/// Unit 17: the formal run command. Not yet implemented; everything refuses.
[<Literal>]
let EnableVariable = "GH164_FORMAL_RUN"

let enabled (lookup: string -> string) = false

type Series = { Target: int; Maximum: int; Limit: int }

type Config = {
    Lookup: string -> string
    Dependencies: FormalDependencies
    RunRoot: string
    Protection: string -> IDisposable option
    Boundary: IIsolationBoundary
    Operator: IOperatorStops
    After: IAfterChecks
    Target: MeasurementHost.FormalPublication.Target
    Metrics: string list
    Home: string
    User: string
    Series: Series
    Request: AttemptRequest }

type Outcome =
    | Disabled
    | Refused of string
    | Ran of AttemptResult list
    | QualificationLost of AttemptResult list

let execute (config: Config) : Outcome = Refused "unimplemented"

let defaultConfig (runRoot: string) (request: AttemptRequest) : Config =
    { Lookup = Environment.GetEnvironmentVariable
      Dependencies = Unchecked.defaultof<FormalDependencies>
      RunRoot = runRoot; Protection = (fun _ -> None); Boundary = defaultBoundary (); Operator = defaultOperatorStops (); After = defaultAfter ()
      Target = { Engine = "threejs"; Workload = request.Collection.Workload; Stage = "display"; Warmup = request.Collection.Warmup; Fixed = None }
      Metrics = []; Home = ""; User = ""; Series = { Target = 1; Maximum = 1; Limit = 0 }; Request = request }
