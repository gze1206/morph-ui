module MeasurementHost.AnchorService

open MeasurementHost.AnchorContract

// The service remains disconnected from the formal runner.
let calculateDecision (_current: int) (_request: Request) : Decision option = None
