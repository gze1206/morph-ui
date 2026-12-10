namespace Morph.Core.Backend

open System
open System.Runtime.CompilerServices
open Morph.Core

/// Structured explanation of a backend failure.
[<Sealed>]
type BackendDiagnostic(code: string, severity: string, nodeId: string, field: string, cause: string) =
    member _.Code = code
    member _.Severity = severity
    member _.NodeId = nodeId
    member _.Field = field
    member _.Cause = cause

/// A capability name and its independently versioned contract.
[<Struct; IsReadOnly>]
type BackendCapability =
    val Name: string
    val Version: int
    new(name, version) = { Name = name; Version = version }

/// Standard capability requirements supported by the backend contract.
[<AbstractClass; Sealed>]
type BackendCapabilities private () =
    static member Render = BackendCapability("morph.render", 1)
    static member Text = BackendCapability("morph.text", 1)
    static member Resource = BackendCapability("morph.resource", 1)
    static member Pointer = BackendCapability("morph.pointer", 1)
    static member KeyboardActivate = BackendCapability("morph.keyboard.activate", 1)
    static member ToolEmit = BackendCapability("morph.tool.emit", 1)
    /// Validates the standard and owner-scoped extension name grammar.
    static member IsValidName(name: string) =
        if String.IsNullOrEmpty name || name.Length > 128 then false
        else
            let parts = name.Split('.')
            let validPart (part: string) =
                part.Length > 0
                && part[0] >= 'a' && part[0] <= 'z'
                && part[part.Length - 1] <> '-'
                && (part |> Seq.forall (fun c -> (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c = '-'))
            ((parts[0] = "morph" && parts.Length >= 2) || (parts[0] = "ext" && parts.Length >= 3))
            && (parts |> Array.forall validPart)

/// A user action emitted by a backend.
[<Struct>]
type BackendEvent =
    val Id: string
    val Event: string
    new(id, eventName) = { Id = id; Event = eventName }

module private RenderValueValidation =
    let finite name value =
        if not (Double.IsFinite(value)) then invalidArg name "Value must be finite."
    let nonnegative name value =
        finite name value
        if value < 0. then invalidArg name "Value must be nonnegative."
    let slice name value =
        nonnegative name value
        if value > float Int32.MaxValue || Math.Floor(value) <> value then invalidArg name "Slice must be an integer within range."
    let color name (value: string) =
        if not (isNull value) then
            let mutable valid = (value.Length = 7 || value.Length = 9) && value[0] = '#'
            let mutable index = 1
            while valid && index < value.Length do
                let c = value[index]
                valid <- (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')
                index <- index + 1
            if not valid then invalidArg name "Color must be #RRGGBB or #RRGGBBAA."
    let required name value =
        if String.IsNullOrEmpty(value) then invalidArg name "Value is required."

/// Bounds in document coordinates or an intersected clip rectangle.
[<Struct; IsReadOnly>]
type BackendRect =
    val X: float
    val Y: float
    val Width: float
    val Height: float
    private new(x, y, width, height) = { X = x; Y = y; Width = width; Height = height }
    static member Create(x, y, width, height) =
        RenderValueValidation.finite "x" x
        RenderValueValidation.finite "y" y
        RenderValueValidation.nonnegative "width" width
        RenderValueValidation.nonnegative "height" height
        RenderValueValidation.finite "width" (x + width)
        RenderValueValidation.finite "height" (y + height)
        BackendRect(x, y, width, height)

/// Source image border widths in left, top, right, bottom order.
[<Struct; IsReadOnly>]
type BackendImageSlice =
    val Left: float
    val Top: float
    val Right: float
    val Bottom: float
    private new(left, top, right, bottom) = { Left = left; Top = top; Right = right; Bottom = bottom }
    static member Create(left, top, right, bottom) =
        RenderValueValidation.slice "left" left
        RenderValueValidation.slice "top" top
        RenderValueValidation.slice "right" right
        RenderValueValidation.slice "bottom" bottom
        BackendImageSlice(left, top, right, bottom)

/// Optional image source, tint and slice. Null strings mean absent values.
[<Struct; IsReadOnly>]
type BackendRenderImage =
    val Source: string
    val Tint: string
    val Slice: Nullable<BackendImageSlice>
    private new(source, tint, slice) = { Source = source; Tint = tint; Slice = slice }
    static member Create(source, tint, slice: Nullable<BackendImageSlice>) =
        RenderValueValidation.color "tint" tint
        BackendRenderImage(source, tint, slice)

/// Text and icon presentation; null fields mean unspecified values.
[<Struct; IsReadOnly>]
type BackendRenderText =
    val Text: string
    val Icon: string
    val Color: string
    val FontSize: Nullable<float>
    val TextAlign: string
    val VerticalAlign: string
    private new(text, icon, color, fontSize, textAlign, verticalAlign) =
        { Text = text; Icon = icon; Color = color; FontSize = fontSize; TextAlign = textAlign; VerticalAlign = verticalAlign }
    static member Create(text, icon, color, fontSize: Nullable<float>, textAlign, verticalAlign) =
        RenderValueValidation.color "color" color
        if fontSize.HasValue then
            RenderValueValidation.finite "fontSize" fontSize.Value
            if fontSize.Value <= 0. then invalidArg "fontSize" "Font size must be positive."
        if not (isNull textAlign) && textAlign <> "left" && textAlign <> "center" && textAlign <> "right" then invalidArg "textAlign" "Invalid alignment."
        if not (isNull verticalAlign) && verticalAlign <> "top" && verticalAlign <> "middle" && verticalAlign <> "bottom" then invalidArg "verticalAlign" "Invalid alignment."
        BackendRenderText(text, icon, color, fontSize, textAlign, verticalAlign)

/// A single backend rendering command, submitted in document order.
[<Struct; IsReadOnly>]
type BackendRenderCommand =
    val NodeId: string
    val Kind: string
    val Bounds: BackendRect
    val Clip: BackendRect
    val Visible: bool
    val Background: string
    val Image: BackendRenderImage
    val Text: BackendRenderText
    private new(nodeId, kind, bounds, clip, visible, background, image, text) =
        { NodeId = nodeId; Kind = kind; Bounds = bounds; Clip = clip; Visible = visible
          Background = background; Image = image; Text = text }
    static member Create(nodeId, kind, bounds: BackendRect, clip: BackendRect, visible, background, image: BackendRenderImage, text: BackendRenderText) =
        RenderValueValidation.required "nodeId" nodeId
        RenderValueValidation.required "kind" kind
        RenderValueValidation.color "background" background
        BackendRenderCommand(nodeId, kind, bounds, clip, visible, background, image, text)

/// Receives a borrowed span; the implementation must copy commands it retains.
type IBackendRenderSink =
    abstract Submit: ReadOnlySpan<BackendRenderCommand> -> unit

/// A single serialized runtime instance. The creator owns and disposes it.
type IBackendInstance =
    inherit IDisposable
    abstract SetState: string * string -> unit
    abstract GetState: string -> string
    abstract SubmitFrame: IBackendRenderSink -> unit
    abstract TryReplace: Document * outref<BackendDiagnostic> -> bool

/// Known input kinds. The default value is not a supported input.
type BackendInputKind =
    | PointerClick = 1
    | KeyDown = 2

/// An input item in document coordinates, or a keyboard key.
[<Struct; IsReadOnly>]
type BackendInput =
    val Kind: BackendInputKind
    val X: float
    val Y: float
    val Key: string
    private new(kind, x, y, key) = { Kind = kind; X = x; Y = y; Key = key }
    static member PointerClick(x, y) = BackendInput(BackendInputKind.PointerClick, x, y, null)
    static member KeyDown(key) = BackendInput(BackendInputKind.KeyDown, 0., 0., key)

/// Optional input capability, negotiated at creation. Input and output buffers are
/// caller-owned and must not be modified or retained by another party during the call.
/// On success count is the number of ordered events written. On buffer-too-small,
/// count is the required capacity; no events or focus changes are committed.
/// Other failures set count to zero and likewise leave the buffer and focus unchanged.
type IBackendInput =
    /// Reports whether this instance supports an input capability at the specified version.
    abstract Supports: BackendCapability -> bool
    /// Reports whether the given key is accepted for keyboard activation.
    abstract SupportsKey: string -> bool
    /// The focused node ID, or null when nothing is focused.
    abstract FocusedId: string with get
    abstract TryDispatch: ReadOnlySpan<BackendInput> * Span<BackendEvent> * outref<int> * outref<BackendDiagnostic> -> bool

/// Implemented by independent backend packages.
type IBackend =
    abstract TryCreate: Document * BackendCapability array * outref<IBackendInstance> * outref<BackendDiagnostic> -> bool

/// Receives immutable diagnostics synchronously in order; the host owns the sink.
type IBackendDiagnosticSink =
    abstract Emit: BackendDiagnostic -> unit

/// Optional creation path for hosts that observe diagnostics. A null sink means no sink;
/// warning-requiring fallbacks must be rejected if their warning cannot be delivered.
type IBackendWithDiagnostics =
    inherit IBackend
    abstract TryCreateWithDiagnostics: Document * BackendCapability array * IBackendDiagnosticSink * outref<IBackendInstance> * outref<BackendDiagnostic> -> bool

/// Font readiness returned by a borrowed text host.
type BackendFontStatus =
    | Pending = 0
    | Ready = 1
    | Failed = 2

/// Immutable font, scale and maximum text width. Zero denotes a zero-width limit.
[<Struct; IsReadOnly>]
type BackendTextPolicy =
    val FontId: string
    val Scale: float
    val WrapWidth: float
    private new(fontId, scale, wrapWidth) = { FontId = fontId; Scale = scale; WrapWidth = wrapWidth }
    static member Create(fontId, scale, wrapWidth) =
        if String.IsNullOrEmpty(fontId) then invalidArg "fontId" "A font ID is required."
        if not (Double.IsFinite(scale)) || scale <= 0. then invalidArg "scale" "Scale must be finite and positive."
        if not (Double.IsFinite(wrapWidth)) || wrapWidth < 0. then invalidArg "wrapWidth" "Wrap width must be finite and nonnegative."
        BackendTextPolicy(fontId, scale, wrapWidth)

/// Immutable text dimensions.
[<Struct; IsReadOnly>]
type BackendTextSize =
    val Width: float
    val Height: float
    new(width, height) = { Width = width; Height = height }

/// Borrowed host, called synchronously on the instance's owner thread.
type IBackendTextHost =
    abstract FontStatus: string * outref<string> -> BackendFontStatus
    abstract Measure: BackendTextPolicy * string -> BackendTextSize
    abstract Draw: BackendTextPolicy * string * BackendTextSize -> unit

/// Opaque token bound to a text session and document generation.
type IBackendPreparedText = interface end

/// A text session and its tokens become invalid on document replacement or disposal.
type IBackendTextSession =
    abstract TryPrepare: string * outref<IBackendPreparedText> * outref<BackendDiagnostic> -> bool
    abstract TryDraw: IBackendPreparedText * outref<BackendDiagnostic> -> bool

/// Optional text service, available after negotiating morph.text@1.
type IBackendText =
    abstract CreateTextSession: IBackendTextHost * BackendTextPolicy * string -> IBackendTextSession

/// A request token issued by a resource slot. Cancellation is signalled when invalidated.
type IBackendResourceTicket =
    abstract Id: string with get
    abstract Cancellation: Threading.CancellationToken with get

/// Outcome of a resource completion or cancellation.
type BackendResourceOutcome =
    | Applied = 1
    | Ignored = 2
    | Retry = 3
    | Rejected = 4

/// Immutable outcome. Retry supplies a ticket; rejected supplies a diagnostic.
[<Sealed>]
type BackendResourceCompletion private (outcome: BackendResourceOutcome, ticket: IBackendResourceTicket, diagnostic: BackendDiagnostic) =
    member _.Outcome = outcome
    member _.Ticket = ticket
    member _.Diagnostic = diagnostic
    static member Applied() = BackendResourceCompletion(BackendResourceOutcome.Applied, Unchecked.defaultof<_>, Unchecked.defaultof<_>)
    static member Ignored() = BackendResourceCompletion(BackendResourceOutcome.Ignored, Unchecked.defaultof<_>, Unchecked.defaultof<_>)
    static member Retry(ticket: IBackendResourceTicket) =
        if obj.ReferenceEquals(ticket, null) then nullArg "ticket"
        BackendResourceCompletion(BackendResourceOutcome.Retry, ticket, Unchecked.defaultof<_>)
    static member Rejected(diagnostic: BackendDiagnostic) =
        if obj.ReferenceEquals(diagnostic, null) then nullArg "diagnostic"
        BackendResourceCompletion(BackendResourceOutcome.Rejected, Unchecked.defaultof<_>, diagnostic)

/// Serialized slot. Completion may be called after disposal for previously issued tickets.
type IBackendResourceSlot =
    abstract Current: IDisposable with get
    abstract CurrentId: string with get
    abstract Begin: string * string -> IBackendResourceTicket
    abstract Cancel: unit -> BackendResourceCompletion
    abstract CompleteSuccess: IBackendResourceTicket * IDisposable -> BackendResourceCompletion
    abstract CompleteFailure: IBackendResourceTicket * string -> BackendResourceCompletion
    abstract CompleteCancelled: IBackendResourceTicket -> BackendResourceCompletion

/// Optional resource slots, available after negotiating morph.resource@1.
type IBackendResources =
    abstract ResourcesFor: string -> IBackendResourceSlot
