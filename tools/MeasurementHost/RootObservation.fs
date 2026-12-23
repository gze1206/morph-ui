module MeasurementHost.RootObservation

open Microsoft.Win32.SafeHandles

type internal RootIdentity = { Volume: uint64; IdLow: uint64; IdHigh: uint64 }
let internal observe (_handle: SafeFileHandle) : RootIdentity option = None
