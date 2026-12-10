using System;
using System.Collections.Generic;
using Morph.Core;
using Morph.Core.Backend;

namespace ExternalBackend {
// A deliberately limited independent backend for one unstyled panel.
public sealed class Backend : IBackend
{
    private readonly bool renderAvailable;
    public Backend() : this(true) { }
    public Backend(bool renderAvailable) { this.renderAvailable = renderAvailable; }
    internal static BackendDiagnostic Unsupported(string field) => new BackendDiagnostic("unsupported-feature", "error", null, field, "The example supports one unstyled panel.");
    internal static bool Validate(Document document, out BackendRenderCommand command, out BackendDiagnostic diagnostic)
    {
        command = default;
        diagnostic = null;
        if (document == null)
        {
            diagnostic = new BackendDiagnostic("invalid-document", "error", null, "document", "A document is required.");
            return false;
        }
        if (document.version != 1) { diagnostic = new BackendDiagnostic("unsupported-version", "error", null, "version", document.version.ToString(System.Globalization.CultureInfo.InvariantCulture)); return false; }
        if (document.name == null || document.root == null || document.viewport == null || document.root.layout == null ||
            !Finite(document.viewport.width) || document.viewport.width <= 0 || !Finite(document.viewport.height) || document.viewport.height <= 0 ||
            string.IsNullOrEmpty(document.root.id) || !Finite(document.root.layout.x) || !Finite(document.root.layout.y) ||
            !Finite(document.root.layout.width) || document.root.layout.width < 0 || !Finite(document.root.layout.height) || document.root.layout.height < 0)
        {
            diagnostic = new BackendDiagnostic("invalid-document", "error", null, "document", "Document, viewport and root geometry must be valid.");
            return false;
        }
        var node = document.root;
        if (node.kind != "panel" || node.children == null || !node.children.IsEmpty || node.style != null || node.bind != null || node.events != null || node.text != null || node.icon != null)
        {
            diagnostic = Unsupported("root");
            return false;
        }
        var layout = node.layout;
        command = new BackendRenderCommand(node.id, node.kind, layout.x, layout.y, layout.width, layout.height,
            0, 0, document.viewport.width, document.viewport.height, true, null, null, null, null, null,
            null, null, null, null, false, 0, 0, 0, 0);
        return true;
    }
    private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    private static bool ValidCapabilityName(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        var parts = name.Split('.');
        if (!((parts[0] == "morph" && parts.Length >= 2) || (parts[0] == "ext" && parts.Length >= 3))) return false;
        foreach (var part in parts)
        {
            if (part.Length == 0 || part[0] < 'a' || part[0] > 'z' || part[part.Length - 1] == '-') return false;
            foreach (var c in part) if (!(c >= 'a' && c <= 'z') && !(c >= '0' && c <= '9') && c != '-') return false;
        }
        return true;
    }
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        instance = null;
        if (required == null) { diagnostic = new BackendDiagnostic("invalid-capabilities", "error", null, "capability", "Required capabilities are null."); return false; }
        if (!renderAvailable) { diagnostic = new BackendDiagnostic("unsupported-capability", "error", null, "capability", BackendCapabilities.Render.Name); return false; }
        foreach (var capability in required)
        {
            if (!ValidCapabilityName(capability.Name)) { diagnostic = new BackendDiagnostic("invalid-capability-name", "error", null, "capability", capability.Name ?? "<null>"); return false; }
            if (capability.Version <= 0) { diagnostic = new BackendDiagnostic("invalid-capability-version", "error", null, "capability", capability.Name + "@" + capability.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)); return false; }
            if (capability.Name != BackendCapabilities.Render.Name) { diagnostic = new BackendDiagnostic("unsupported-capability", "error", null, "capability", capability.Name ?? "<null>"); return false; }
            if (capability.Version != BackendCapabilities.Render.Version) { diagnostic = new BackendDiagnostic("unsupported-capability-version", "error", null, "capability", capability.Name + "@" + capability.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)); return false; }
        }
        if (!Validate(document, out var command, out diagnostic)) return false;
        instance = new Instance(command);
        return true;
    }
    private sealed class Instance : IBackendInstance
    {
        private readonly Dictionary<string, string> state = new Dictionary<string, string>();
        private BackendRenderCommand command;
        private bool disposed;
        private readonly int owner = Environment.CurrentManagedThreadId;
        private bool busy;
        internal Instance(BackendRenderCommand command) { this.command = command; }
        private void Check() { if (owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Wrong thread."); if (busy) throw new InvalidOperationException("Reentrant call."); if (disposed) throw new ObjectDisposedException("Instance"); }
        public void SetState(string key, string value) { Check(); state[key] = value; }
        public string GetState(string key) { Check(); return state.TryGetValue(key, out var value) ? value : null; }
        public void SubmitFrame(IBackendRenderSink sink) { Check(); busy = true; try { sink.Submit(new[] { command }); } finally { busy = false; } }
        public bool TryReplace(Document document, out BackendDiagnostic diagnostic) { Check(); if (!Validate(document, out var next, out diagnostic)) return false; command = next; return true; }
        public bool TryClickAt(double x, double y, out BackendEvent value, out BackendDiagnostic diagnostic) { Check(); value = default; diagnostic = Unsupported("pointer"); return false; }
        public bool TryKeyDown(string key, out BackendEvent value, out BackendDiagnostic diagnostic) { Check(); value = default; diagnostic = Unsupported("keyboard"); return false; }
        public void Dispose() { if (owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Wrong thread."); if (busy) throw new InvalidOperationException("Reentrant call."); if (disposed) return; disposed = true; state.Clear(); }
    }
}
}
