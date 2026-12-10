namespace Morph.Core.Backend

open System

// Internal service experiments; public contracts are settled after engine prototypes.
[<Struct>]
type internal TextPolicy = { FontId: string; Scale: float; WrapWidth: float }
[<Struct>]
type internal TextSize = { Width: float; Height: float }
type internal FontStatus = FontPending | FontReady | FontFailed of string
[<Struct>]
type internal ServiceDiagnostic = { Code: string; Severity: string; NodeId: string; Field: string; Cause: string }

[<AllowNullLiteral>]
type internal IDiagnosticSink =
    abstract Emit: ServiceDiagnostic -> unit

module internal Diagnostics =
    let report (sink: IDiagnosticSink) (diagnostic: ServiceDiagnostic) =
        if not (obj.ReferenceEquals(sink, null)) then sink.Emit(diagnostic)
type internal ITextHost =
    abstract FontStatus: string -> FontStatus
    abstract Measure: TextPolicy * string -> TextSize
    abstract Draw: TextPolicy * string * TextSize -> unit

type internal CallbackGate() =
    let mutable entered = false
    member _.Check() = if entered then invalidOp "Reentrant calls are not supported."
    member this.Enter() = this.Check(); entered <- true
    member _.Exit() = entered <- false
type internal InstanceLifetime(gate: CallbackGate) =
    let ownerThread = Threading.Thread.CurrentThread.ManagedThreadId
    let mutable disposed = false
    let mutable generation = 0L
    member _.Generation = generation
    member _.Invalidate() = generation <- generation + 1L
    member _.Check() =
        if Threading.Thread.CurrentThread.ManagedThreadId <> ownerThread then invalidOp "Instance must be used on its creating thread."
        if disposed then raise (ObjectDisposedException("MemoryInstance"))
        gate.Check()
    member this.Enter() = this.Check(); gate.Enter()
    member _.Exit() = gate.Exit()
    member _.MarkDisposed() = disposed <- true
[<Sealed>]
type internal PreparedText(owner: obj, policy: TextPolicy, text: string, size: TextSize) =
    member _.BelongsTo(candidate: obj) = obj.ReferenceEquals(owner, candidate)
    member _.Policy = policy
    member _.Text = text
    member _.Size = size

type internal TextSession(host: ITextHost, policy: TextPolicy, ?fallbackFontId: string, ?lifetime: InstanceLifetime, ?diagnosticSink: IDiagnosticSink) =
    let identity = obj()
    let guard = match lifetime with Some value -> value | None -> InstanceLifetime(CallbackGate())
    let generation = guard.Generation
    let checkGeneration () =
        guard.Check()
        if guard.Generation <> generation then invalidOp "Text session belongs to a previous document."
    do
        if obj.ReferenceEquals(host, null) then nullArg "host"
        if String.IsNullOrEmpty(policy.FontId) then invalidArg "policy" "A font ID is required."
        if fallbackFontId |> Option.exists String.IsNullOrEmpty then invalidArg "fallbackFontId" "Fallback font ID must not be empty."
        if not (Double.IsFinite(policy.Scale)) || policy.Scale <= 0. then invalidArg "policy" "Scale must be finite and positive."
        if not (Double.IsFinite(policy.WrapWidth)) || policy.WrapWidth < 0. then invalidArg "policy" "Wrap width must be finite and nonnegative."
    let status selected =
        try
            guard.Enter()
            let fontStatus =
                try host.FontStatus(selected.FontId)
                finally guard.Exit()
            match fontStatus with
            | FontReady -> Ok selected
            | FontPending -> Error { Code = "font-pending"; Severity = "warning"; NodeId = null; Field = "font"; Cause = selected.FontId }
            | FontFailed cause -> Error { Code = "font-failed"; Severity = "error"; NodeId = null; Field = "font"; Cause = cause }
        with error -> Error { Code = "font-status-failed"; Severity = "error"; NodeId = null; Field = "font"; Cause = error.Message }
    let readiness () =
        match status policy, fallbackFontId with
        | Error error, Some fallback when error.Code = "font-failed" && not (String.IsNullOrEmpty(fallback)) ->
            match status { policy with FontId = fallback } with
            | Error diagnostic -> Error diagnostic
            | Ok selected ->
                match diagnosticSink with
                | None -> Error { Code = "diagnostic-required"; Severity = "error"; NodeId = null; Field = "font"; Cause = "Font failure: " + error.Cause + "; fallback: " + fallback + "; diagnostic sink required." }
                | Some sink when obj.ReferenceEquals(sink, null) -> Error { Code = "diagnostic-required"; Severity = "error"; NodeId = null; Field = "font"; Cause = "Font failure: " + error.Cause + "; fallback: " + fallback + "; diagnostic sink required." }
                | Some sink ->
                    try
                        guard.Enter()
                        try
                            sink.Emit({ Code = "font-unavailable"; Severity = "warning"; NodeId = null; Field = "font"; Cause = error.Cause })
                            sink.Emit({ Code = "font-fallback"; Severity = "warning"; NodeId = null; Field = "font"; Cause = fallback })
                        finally guard.Exit()
                        Ok selected
                    with
                    | :? OutOfMemoryException -> reraise ()
                    | sinkError -> Error { Code = "diagnostic-sink-failed"; Severity = "error"; NodeId = null; Field = "font"; Cause = "Font failure: " + error.Cause + "; fallback: " + fallback + "; diagnostic sink failed: " + sinkError.Message }
        | result, _ -> result
    let measure selected text =
        try
            guard.Enter()
            let size =
                try host.Measure(selected, text)
                finally guard.Exit()
            if Double.IsFinite(size.Width) && size.Width >= 0. && Double.IsFinite(size.Height) && size.Height >= 0. then Ok size
            else Error { Code = "invalid-text-metrics"; Severity = "error"; NodeId = null; Field = "text"; Cause = "Measured dimensions must be finite and nonnegative." }
        with error -> Error { Code = "text-measure-failed"; Severity = "error"; NodeId = null; Field = "text"; Cause = error.Message }
    member _.Prepare(text: string) =
        checkGeneration ()
        if isNull text then nullArg "text"
        match readiness () with
        | Error error -> Error error
        | Ok selected ->
            match measure selected text with
            | Error error -> Error error
            | Ok size -> Ok (PreparedText(identity, selected, text, size))
    member _.DrawPrepared(prepared: PreparedText) =
        checkGeneration ()
        if obj.ReferenceEquals(prepared, null) || not (prepared.BelongsTo(identity)) then invalidArg "prepared" "Text belongs to another session."
        match status prepared.Policy with
        | Error error -> Error error
        | Ok selected ->
            try
                guard.Enter()
                try host.Draw(selected, prepared.Text, prepared.Size)
                finally guard.Exit()
                Ok ()
            with error -> Error { Code = "text-draw-failed"; Severity = "error"; NodeId = null; Field = "text"; Cause = error.Message }
    member this.Measure(text: string) =
        match this.Prepare(text) with
        | Error error -> Error error
        | Ok prepared -> Ok prepared.Size
    member this.Draw(text: string) =
        match this.Prepare(text) with
        | Error error -> Error error
        | Ok prepared -> this.DrawPrepared(prepared)
[<Struct>]
type internal ResourceTicket =
    val internal Owner: obj
    val internal Revision: int64
    val Id: string
    val Cancellation: Threading.CancellationToken
    new(owner, revision, id, cancellation) = { Owner = owner; Revision = revision; Id = id; Cancellation = cancellation }

type internal ResourceResult = ResourceSuccess of IDisposable | ResourceFailure of string | ResourceCancelled

type internal ResourceCompletion = ResourceApplied | ResourceRetry of ResourceTicket | ResourceRejected of ServiceDiagnostic | ResourceIgnored

type internal ResourceSession(gate: CallbackGate, ?diagnosticSink: IDiagnosticSink) =
    let ownerThread = Threading.Thread.CurrentThread.ManagedThreadId
    let owner = obj()
    let mutable revision = 0L
    let mutable pending: (ResourceTicket * Threading.CancellationTokenSource * string option) option = None
    let mutable current: IDisposable option = None
    let mutable currentId: string = null
    let released = Runtime.CompilerServices.ConditionalWeakTable<IDisposable, obj>()
    let mutable disposed = false
    let checkThread () =
        if Threading.Thread.CurrentThread.ManagedThreadId <> ownerThread then invalidOp "Resource session must be used on its creating thread."
        gate.Check()
    let check () =
        checkThread ()
        if disposed then raise (ObjectDisposedException("ResourceSession"))
    let cancelPending () =
        match pending with
        | Some (_, cancellation, _) ->
            pending <- None
            gate.Enter()
            try cancellation.Cancel()
            finally
                gate.Exit()
                cancellation.Dispose()
        | None -> ()
    let wasReleased (lease: IDisposable) =
        let mutable marker = Unchecked.defaultof<obj>
        released.TryGetValue(lease, &marker)
    let releaseLease (lease: IDisposable) =
        if not (wasReleased lease) then
            released.Add(lease, obj())
            gate.Enter()
            try lease.Dispose()
            finally gate.Exit()
    let releaseCurrent () =
        match current with
        | Some lease ->
            current <- None
            currentId <- null
            releaseLease lease
        | None -> ()
    let reset () =
        let mutable cancelError: exn option = None
        try cancelPending () with error -> cancelError <- Some error
        try releaseCurrent ()
        with releaseError ->
            match cancelError with
            | Some previous -> raise (AggregateException(previous, releaseError))
            | None -> reraise ()
        match cancelError with
        | Some error -> Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()
        | None -> ()
    let start id fallback =
        revision <- revision + 1L
        let cancellation = new Threading.CancellationTokenSource()
        let ticket = ResourceTicket(owner, revision, id, cancellation.Token)
        pending <- Some (ticket, cancellation, fallback)
        ticket
    member _.Current =
        check ()
        current
    member _.CurrentId =
        check ()
        currentId
    member _.Begin(id: string, ?fallbackId: string) =
        check ()
        if String.IsNullOrEmpty(id) then invalidArg "id" "Resource ID is required."
        if fallbackId |> Option.exists String.IsNullOrEmpty then invalidArg "fallbackId" "Fallback ID must not be empty."
        cancelPending ()
        start id fallbackId
    member _.Cancel() =
        check ()
        match pending with
        | None -> ResourceIgnored
        | Some (ticket, _, _) ->
            cancelPending ()
            ResourceRejected { Code = "resource-cancelled"; Severity = "warning"; NodeId = null; Field = "resource"; Cause = ticket.Id }
    member _.Complete(ticket: ResourceTicket, result: ResourceResult) =
        checkThread ()
        match result with
        | ResourceSuccess lease when obj.ReferenceEquals(lease, null) -> nullArg "result"
        | _ -> ()
        let currentRequest =
            match pending with
            | Some (active, _, _) -> obj.ReferenceEquals(ticket.Owner, owner) && ticket.Revision = active.Revision
            | None -> false
        if not currentRequest || disposed then
            match result, current with
            | ResourceSuccess lease, Some active when obj.ReferenceEquals(lease, active) -> ()
            | ResourceSuccess lease, _ when not (obj.ReferenceEquals(lease, null)) -> releaseLease lease
            | _ -> ()
            ResourceIgnored
        else
            let _, cancellation, fallback = Option.get pending
            match result with
            | ResourceSuccess lease when wasReleased lease -> invalidArg "result" "Resource lease was already released."
            | _ -> ()
            match result with
            | ResourceCancelled -> cancelPending ()
            | _ -> pending <- None; cancellation.Dispose()
            match result with
            | ResourceSuccess lease ->
                match current with
                | Some old when obj.ReferenceEquals(old, lease) -> ()
                | _ ->
                    try releaseCurrent ()
                    with previousError ->
                        try releaseLease lease
                        with newError -> raise (AggregateException(previousError, newError))
                        reraise ()
                    current <- Some lease
                currentId <- ticket.Id
                ResourceApplied
            | ResourceFailure cause ->
                match fallback with
                | Some id ->
                    match diagnosticSink with
                    | None -> ResourceRejected { Code = "diagnostic-required"; Severity = "error"; NodeId = null; Field = "resource"; Cause = "Resource failure: " + cause + "; fallback: " + id + "; diagnostic sink required." }
                    | Some sink when obj.ReferenceEquals(sink, null) -> ResourceRejected { Code = "diagnostic-required"; Severity = "error"; NodeId = null; Field = "resource"; Cause = "Resource failure: " + cause + "; fallback: " + id + "; diagnostic sink required." }
                    | Some sink ->
                        try
                            gate.Enter()
                            try sink.Emit({ Code = "resource-fallback"; Severity = "warning"; NodeId = null; Field = "resource"; Cause = id })
                            finally gate.Exit()
                            ResourceRetry (start id None)
                        with
                        | :? OutOfMemoryException -> reraise ()
                        | sinkError -> ResourceRejected { Code = "diagnostic-sink-failed"; Severity = "error"; NodeId = null; Field = "resource"; Cause = "Resource failure: " + cause + "; fallback: " + id + "; diagnostic sink failed: " + sinkError.Message }
                | None -> ResourceRejected { Code = "resource-failed"; Severity = "error"; NodeId = null; Field = "resource"; Cause = cause }
            | ResourceCancelled ->
                ResourceRejected { Code = "resource-cancelled"; Severity = "warning"; NodeId = null; Field = "resource"; Cause = ticket.Id }
    member internal _.Reset() =
        check ()
        reset ()
    interface IDisposable with
        member _.Dispose() =
            checkThread ()
            if not disposed then
                disposed <- true
                reset ()

// Public candidate adapters preserve the internal session's ownership and lifetime checks.
type internal PublicTextHost(host: IBackendTextHost) =
    let toPolicy (policy: TextPolicy) = BackendTextPolicy.Create(policy.FontId, policy.Scale, policy.WrapWidth)
    interface ITextHost with
        member _.FontStatus(id) =
            let mutable cause = null
            match host.FontStatus(id, &cause) with
            | BackendFontStatus.Pending -> FontPending
            | BackendFontStatus.Ready -> FontReady
            | BackendFontStatus.Failed -> FontFailed (if String.IsNullOrEmpty(cause) then "Unknown font failure." else cause)
            | _ -> invalidOp "Unknown font status."
        member _.Measure(policy, text) =
            let size = host.Measure(toPolicy policy, text)
            { Width = size.Width; Height = size.Height }
        member _.Draw(policy, text, size) = host.Draw(toPolicy policy, text, BackendTextSize(size.Width, size.Height))

type internal PublicPreparedText(prepared: PreparedText) =
    member _.Inner = prepared
    interface IBackendPreparedText

type internal PublicTextSession(session: TextSession) =
    let diagnostic (value: ServiceDiagnostic) = BackendDiagnostic(value.Code, value.Severity, value.NodeId, value.Field, value.Cause)
    interface IBackendTextSession with
        member _.TryPrepare(text, prepared, error) =
            match session.Prepare(text) with
            | Ok value -> prepared <- PublicPreparedText(value) :> IBackendPreparedText; error <- Unchecked.defaultof<_>; true
            | Error value -> prepared <- Unchecked.defaultof<_>; error <- diagnostic value; false
        member _.TryDraw(prepared, error) =
            let token =
                match prepared with
                | :? PublicPreparedText as value -> value.Inner
                | _ -> invalidArg "prepared" "Invalid prepared text."
            match session.DrawPrepared(token) with
            | Ok () -> error <- Unchecked.defaultof<_>; true
            | Error value -> error <- diagnostic value; false

// Public ticket wrappers retain the issuing slot identity and expose no mutable fields.
type internal PublicResourceTicket(owner: obj, ticket: ResourceTicket) =
    member _.Owner = owner
    member _.Inner = ticket
    interface IBackendResourceTicket with
        member _.Id = ticket.Id
        member _.Cancellation = ticket.Cancellation

type internal PublicResourceSlot(session: ResourceSession) =
    let wrap (ticket: ResourceTicket) = PublicResourceTicket(session, ticket) :> IBackendResourceTicket
    let unwrap (ticket: IBackendResourceTicket) =
        match ticket with
        | :? PublicResourceTicket as value when obj.ReferenceEquals(value.Owner, session) -> value.Inner
        | _ -> invalidArg "ticket" "Ticket belongs to another slot or is invalid."
    let completion value =
        match value with
        | ResourceApplied -> BackendResourceCompletion.Applied()
        | ResourceIgnored -> BackendResourceCompletion.Ignored()
        | ResourceRetry ticket -> BackendResourceCompletion.Retry(wrap ticket)
        | ResourceRejected value -> BackendResourceCompletion.Rejected(BackendDiagnostic(value.Code, value.Severity, value.NodeId, value.Field, value.Cause))
    interface IBackendResourceSlot with
        member _.Current = session.Current |> Option.toObj
        member _.CurrentId = session.CurrentId
        member _.Begin(id, fallbackId) =
            let fallback = if isNull fallbackId then None else Some fallbackId
            session.Begin(id, ?fallbackId = fallback) |> wrap
        member _.Cancel() = session.Cancel() |> completion
        member _.CompleteSuccess(ticket, lease) = session.Complete(unwrap ticket, ResourceSuccess lease) |> completion
        member _.CompleteFailure(ticket, cause) =
            let reason = if String.IsNullOrEmpty(cause) then "Unknown resource failure." else cause
            session.Complete(unwrap ticket, ResourceFailure reason) |> completion
        member _.CompleteCancelled(ticket) = session.Complete(unwrap ticket, ResourceCancelled) |> completion
