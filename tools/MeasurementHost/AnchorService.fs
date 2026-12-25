module MeasurementHost.AnchorService

open System
open MeasurementHost.AnchorContract

// The service remains disconnected from the formal runner.
let calculateDecision (current: int) (request: Request) : Decision option =
    if String.IsNullOrWhiteSpace request.Id || String.IsNullOrWhiteSpace request.Hash then None
    elif current = request.Expected && request.Expected <> Int32.MaxValue && request.Next = request.Expected + 1 then Some Applied
    else Some NotApplied

// The persisted anchor value has its own canonical record.
let calculateAnchorDecision (_current: AnchorRecord.AnchorState) (_expected: AnchorRecord.AnchorState) (_next: AnchorRecord.AnchorState) : Decision option = None
