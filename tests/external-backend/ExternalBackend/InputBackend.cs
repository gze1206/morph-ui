using System;
using System.Collections.Generic;
using Morph.Core;
using Morph.Core.Backend;

namespace ExternalBackend {
// Narrow independent sample: one panel with one unstyled clickable button.
public sealed class InputBackend : IBackend
{
    private readonly bool pointerAvailable, keyboardAvailable;
    public InputBackend() : this(true, true) { }
    public InputBackend(bool pointerAvailable, bool keyboardAvailable) { this.pointerAvailable = pointerAvailable; this.keyboardAvailable = keyboardAvailable; }
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        instance = null;
        diagnostic = null;
        if (!InputInstance.TryRead(document, out var geometry)) { diagnostic = Error("invalid-document", "document", "Expected one panel and one button."); return false; }
        if (required == null) { diagnostic = Error("invalid-capabilities", "capability", "Required capabilities are null."); return false; }
        foreach (var capability in required)
        {
            if (!BackendCapabilities.IsValidName(capability.Name)) { diagnostic = Error("invalid-capability-name", "capability", "Invalid capability name."); return false; }
            if (capability.Version <= 0) { diagnostic = Error("invalid-capability-version", "capability", capability.Name + "@" + capability.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)); return false; }
            if (capability.Name != BackendCapabilities.Render.Name && capability.Name != BackendCapabilities.Pointer.Name && capability.Name != BackendCapabilities.KeyboardActivate.Name) { diagnostic = Error("unsupported-capability", "capability", capability.Name); return false; }
            if ((capability.Name == BackendCapabilities.Pointer.Name && !pointerAvailable) || (capability.Name == BackendCapabilities.KeyboardActivate.Name && !keyboardAvailable)) { diagnostic = Error("unsupported-capability", "capability", capability.Name); return false; }
            if (capability.Version != 1) { diagnostic = Error("unsupported-capability-version", "capability", capability.Name + "@" + capability.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)); return false; }
        }
        instance = new InputInstance(geometry, pointerAvailable, keyboardAvailable);
        return true;
    }
    private static BackendDiagnostic Error(string code, string field, string cause) => new BackendDiagnostic(code, "error", null, field, cause);
    private readonly struct Geometry
    {
        public readonly string PanelId, ButtonId, Action;
        public readonly double X, Y, Width, Height, ViewWidth, ViewHeight;
        public Geometry(string panelId, string buttonId, string action, double x, double y, double width, double height, double viewWidth, double viewHeight)
        { PanelId = panelId; ButtonId = buttonId; Action = action; X = x; Y = y; Width = width; Height = height; ViewWidth = viewWidth; ViewHeight = viewHeight; }
    }
    private sealed class InputInstance : IBackendInstance, IBackendInput
    {
        private Geometry geometry;
        private readonly Dictionary<string, string> state = new Dictionary<string, string>();
        private readonly int owner = Environment.CurrentManagedThreadId;
        private bool busy, disposed;
        private readonly bool pointerAvailable, keyboardAvailable;
        private string focus;
        internal InputInstance(Geometry geometry, bool pointerAvailable, bool keyboardAvailable) { this.geometry = geometry; this.pointerAvailable = pointerAvailable; this.keyboardAvailable = keyboardAvailable; }
        internal static bool TryRead(Document document, out Geometry geometry)
        {
            geometry = default;
            if (document == null || document.version != 1 || document.name == null || document.viewport == null || document.root == null || document.root.layout == null || document.root.children == null || document.root.children.IsEmpty || !document.root.children.Tail.IsEmpty) return false;
            var panel = document.root;
            var button = panel.children.Head;
            if (panel.style != null || panel.bind != null || panel.events != null || panel.text != null || panel.icon != null || panel.grid != null || panel.layout.x != 0 || panel.layout.y != 0 || panel.layout.width != document.viewport.width || panel.layout.height != document.viewport.height) return false;
            if (panel.kind != "panel" || button == null || button.kind != "button" || button.layout == null || button.events == null || string.IsNullOrEmpty(button.events.click) || string.IsNullOrEmpty(panel.id) || string.IsNullOrEmpty(button.id) || button.children == null || !button.children.IsEmpty || button.style != null || button.bind != null || button.text != null || button.icon != null || button.grid != null || panel.id == button.id) return false;
            double x = panel.layout.x + button.layout.x, y = panel.layout.y + button.layout.y;
            if (!Finite(x) || !Finite(y) || !Finite(button.layout.width) || !Finite(button.layout.height) || !Finite(x + button.layout.width) || !Finite(y + button.layout.height) || !Finite(document.viewport.width) || !Finite(document.viewport.height) || button.layout.width < 0 || button.layout.height < 0 || document.viewport.width <= 0 || document.viewport.height <= 0) return false;
            geometry = new Geometry(panel.id, button.id, button.events.click, x, y, button.layout.width, button.layout.height, document.viewport.width, document.viewport.height);
            return true;
        }
        private static bool Finite(double x) => !double.IsNaN(x) && !double.IsInfinity(x);
        private void Check() { if (owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Wrong thread."); if (busy) throw new InvalidOperationException("Reentrant call."); if (disposed) throw new ObjectDisposedException("InputInstance"); }
        public bool Supports(BackendCapability capability) { Check(); return capability.Version == 1 && ((pointerAvailable && capability.Name == BackendCapabilities.Pointer.Name) || (keyboardAvailable && capability.Name == BackendCapabilities.KeyboardActivate.Name)); }
        public bool SupportsKey(string key) { Check(); return keyboardAvailable && (key == "Enter" || key == " "); }
        public string FocusedId { get { Check(); return focus; } }
        private bool Step(BackendInput input, ref string nextFocus, out BackendEvent value, out BackendDiagnostic error)
        {
            value = default; error = null;
            if (input.Kind == BackendInputKind.PointerClick && !pointerAvailable) { error = Error("unsupported-capability", "input", BackendCapabilities.Pointer.Name); return false; }
            if (input.Kind == BackendInputKind.KeyDown && !keyboardAvailable) { error = Error("unsupported-capability", "input", BackendCapabilities.KeyboardActivate.Name); return false; }
            if (input.Kind == BackendInputKind.PointerClick)
            {
                if (!Finite(input.X) || !Finite(input.Y)) { error = Error("invalid-input", "pointer", "Pointer coordinates must be finite."); return false; }
                bool hit = input.X >= geometry.X && input.X < geometry.X + geometry.Width && input.Y >= geometry.Y && input.Y < geometry.Y + geometry.Height && input.X >= 0 && input.X < geometry.ViewWidth && input.Y >= 0 && input.Y < geometry.ViewHeight;
                nextFocus = hit ? geometry.ButtonId : null;
                if (hit) value = new BackendEvent(geometry.ButtonId, geometry.Action);
                return hit;
            }
            if (input.Kind == BackendInputKind.KeyDown)
            {
                if (input.Key != "Enter" && input.Key != " ") { error = Error("unsupported-key", "key", "Unsupported key."); return false; }
                if (nextFocus == geometry.ButtonId) { value = new BackendEvent(geometry.ButtonId, geometry.Action); return true; }
                return false;
            }
            error = Error("unsupported-input", "input", "Unknown input kind."); return false;
        }
        public bool TryDispatch(ReadOnlySpan<BackendInput> inputs, Span<BackendEvent> events, out int count, out BackendDiagnostic diagnostic)
        {
            Check(); count = 0; diagnostic = null; var nextFocus = focus;
            for (int i = 0; i < inputs.Length; i++)
            {
                bool emitted = Step(inputs[i], ref nextFocus, out _, out diagnostic);
                if (diagnostic != null) { diagnostic = new BackendDiagnostic(diagnostic.Code, diagnostic.Severity, diagnostic.NodeId, diagnostic.Field, diagnostic.Cause + " (input[" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "])"); count = 0; return false; }
                if (emitted) count++;
            }
            if (events.Length < count) { diagnostic = Error("buffer-too-small", "events", "Output buffer cannot hold all events."); return false; }
            var replayFocus = focus; var cursor = 0;
            for (int i = 0; i < inputs.Length; i++) if (Step(inputs[i], ref replayFocus, out var value, out _)) events[cursor++] = value;
            focus = nextFocus;
            return true;
        }
        public void SetState(string key, string value) { Check(); state[key] = value; }
        public string GetState(string key) { Check(); return state.TryGetValue(key, out var value) ? value : null; }
        public void SubmitFrame(IBackendRenderSink sink)
        {
            Check(); if (sink == null) throw new ArgumentNullException(nameof(sink));
            var frame = new[] {
                BackendRenderCommand.Create(geometry.PanelId, "panel", BackendRect.Create(0, 0, geometry.ViewWidth, geometry.ViewHeight), BackendRect.Create(0, 0, geometry.ViewWidth, geometry.ViewHeight), true, null, default, default),
                BackendRenderCommand.Create(geometry.ButtonId, "button", BackendRect.Create(geometry.X, geometry.Y, geometry.Width, geometry.Height), BackendRect.Create(0, 0, geometry.ViewWidth, geometry.ViewHeight), true, null, default, default)
            };
            busy = true; try { sink.Submit(frame); } finally { busy = false; }
        }
        public bool TryReplace(Document document, out BackendDiagnostic diagnostic)
        {
            Check();
            if (!TryRead(document, out var candidate)) { diagnostic = Error("invalid-document", "document", "Expected one panel and one button."); return false; }
            geometry = candidate; focus = null; diagnostic = null; return true;
        }
        public void Dispose() { if (owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Wrong thread."); if (busy) throw new InvalidOperationException("Reentrant call."); if (disposed) return; disposed = true; focus = null; state.Clear(); }
    }
}
}
