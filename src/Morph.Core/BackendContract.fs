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

/// A single backend rendering command, submitted in document order.
[<Struct>]
type BackendRenderCommand =
    val NodeId: string
    val Kind: string
    val X: float
    val Y: float
    val Width: float
    val Height: float
    val ClipX: float
    val ClipY: float
    val ClipWidth: float
    val ClipHeight: float
    val Visible: bool
    val Background: string
    val Text: string
    val Image: string
    val ImageTint: string
    val Icon: string
    val Color: string
    val FontSize: Nullable<float>
    val TextAlign: string
    val VerticalAlign: string
    val HasImageSlice: bool
    val SliceLeft: float
    val SliceTop: float
    val SliceRight: float
    val SliceBottom: float
    new(nodeId, kind, x, y, width, height, clipX, clipY, clipWidth, clipHeight, visible, background, text, image, imageTint, icon, color, fontSize, textAlign, verticalAlign, hasImageSlice, sliceLeft, sliceTop, sliceRight, sliceBottom) =
        { NodeId = nodeId; Kind = kind; X = x; Y = y; Width = width; Height = height
          ClipX = clipX; ClipY = clipY; ClipWidth = clipWidth; ClipHeight = clipHeight
          Visible = visible; Background = background; Text = text; Image = image; ImageTint = imageTint; Icon = icon
          Color = color; FontSize = fontSize; TextAlign = textAlign; VerticalAlign = verticalAlign; HasImageSlice = hasImageSlice
          SliceLeft = sliceLeft; SliceTop = sliceTop; SliceRight = sliceRight; SliceBottom = sliceBottom }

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
    /// The focused node ID, or null when nothing is focused.
    /// Reports whether this instance supports an input capability at the specified version.
    abstract Supports: BackendCapability -> bool
    /// Reports whether the given key is accepted for keyboard activation.
    abstract SupportsKey: string -> bool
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
