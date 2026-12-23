module MeasurementHost.WindowsPathObservation

open System
open MeasurementHost.RootObservation

type internal IOps =
    abstract Open: string -> IDisposable
    abstract Identity: IDisposable -> RootIdentity option
    abstract FinalPath: IDisposable -> string option

let internal check (_ops: IOps) (_root: string) (_rootId: RootIdentity) (_parts: string list) : IDisposable option = None
