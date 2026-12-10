using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Morph.Core;
using Morph.Core.Backend;

// Test-only access for the local Smoke fixture; this is not an extension mechanism.
[assembly: InternalsVisibleTo("Smoke")]

namespace ExternalBackend {
// A deliberately limited independent backend for one unstyled panel.
public sealed class Backend : IBackendWithDiagnostics
{
    private readonly bool renderAvailable;
    public Backend() : this(true) { }
    internal Backend(bool renderAvailable) { this.renderAvailable = renderAvailable; }
    internal static BackendDiagnostic Unsupported(string nodeId, string field) => new BackendDiagnostic("unsupported-feature", "error", nodeId, field, "Unsupported render feature: " + field + ".");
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
        if (!Finite(node.layout.x + node.layout.width)) { diagnostic = new BackendDiagnostic("invalid-document", "error", node.id, "layout.width", "Right edge must be finite."); return false; }
        if (!Finite(node.layout.y + node.layout.height)) { diagnostic = new BackendDiagnostic("invalid-document", "error", node.id, "layout.height", "Bottom edge must be finite."); return false; }
        string unsupported = null;
        if (node.kind != "panel") unsupported = "kind";
        else if (node.children == null || !node.children.IsEmpty) unsupported = "children";
        else if (node.style != null)
        {
            var style = node.style;
            if (style.background != null) unsupported = "style.background";
            else if (style.image != null) unsupported = "style.image";
            else if (style.imageTint != null) unsupported = "style.imageTint";
            else if (style.imageSlice != null) unsupported = "style.imageSlice";
            else if (style.color != null) unsupported = "style.color";
            else if (style.clip) unsupported = "style.clip";
            else if (style.fontSize.HasValue) unsupported = "style.fontSize";
            else if (style.textAlign != null) unsupported = "style.textAlign";
            else if (style.verticalAlign != null) unsupported = "style.verticalAlign";
            else unsupported = "style";
        }
        else if (node.bind != null) unsupported = "bind";
        else if (node.events != null) unsupported = "events";
        else if (node.text != null) unsupported = "text";
        else if (node.icon != null) unsupported = "icon";
        if (unsupported != null)
        {
            diagnostic = Unsupported(node.id, unsupported);
            return false;
        }
        var layout = node.layout;
        command = BackendRenderCommand.Create(node.id, node.kind,
            BackendRect.Create(layout.x, layout.y, layout.width, layout.height),
            BackendRect.Create(0, 0, document.viewport.width, document.viewport.height), true, null, default, default);
        return true;
    }
    private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        instance = null;
        if (!Validate(document, out var command, out diagnostic)) return false;
        if (required == null) { diagnostic = new BackendDiagnostic("invalid-capabilities", "error", null, "capability", "Required capabilities are null."); return false; }
        if (!renderAvailable) { diagnostic = new BackendDiagnostic("unsupported-capability", "error", null, "capability", BackendCapabilities.Render.Name); return false; }
        foreach (var capability in required)
        {
            if (!BackendCapabilities.IsValidName(capability.Name)) { diagnostic = new BackendDiagnostic("invalid-capability-name", "error", null, "capability", "Invalid capability name."); return false; }
            if (capability.Version <= 0) { diagnostic = new BackendDiagnostic("invalid-capability-version", "error", null, "capability", capability.Name + "@" + capability.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)); return false; }
            if (capability.Name != BackendCapabilities.Render.Name) { diagnostic = new BackendDiagnostic("unsupported-capability", "error", null, "capability", capability.Name ?? "<null>"); return false; }
            if (capability.Version != BackendCapabilities.Render.Version) { diagnostic = new BackendDiagnostic("unsupported-capability-version", "error", null, "capability", capability.Name + "@" + capability.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)); return false; }
        }
        instance = new Instance(command);
        return true;
    }
    public bool TryCreateWithDiagnostics(Document document, BackendCapability[] required, IBackendDiagnosticSink sink, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        if (TryCreate(document, required, out instance, out diagnostic))
        {
            ((Instance)instance).SetDiagnosticSink(sink);
            return true;
        }
        if (sink != null)
        {
            try { sink.Emit(diagnostic); }
            catch (Exception error) when (!(error is OutOfMemoryException))
            { diagnostic = new BackendDiagnostic(diagnostic.Code, diagnostic.Severity, diagnostic.NodeId, diagnostic.Field, diagnostic.Cause + "; diagnostic sink failed: " + error.Message); }
        }
        return false;
    }
    private sealed class Instance : IBackendInstance
    {
        private readonly Dictionary<string, string> state = new Dictionary<string, string>();
        private BackendRenderCommand command;
        private bool disposed;
        private readonly int owner = Environment.CurrentManagedThreadId;
        private bool busy;
        private IBackendDiagnosticSink diagnosticSink;
        internal void SetDiagnosticSink(IBackendDiagnosticSink sink) { diagnosticSink = sink; }
        private BackendDiagnostic Report(BackendDiagnostic diagnostic)
        {
            if (diagnosticSink == null) return diagnostic;
            busy = true;
            try { diagnosticSink.Emit(diagnostic); return diagnostic; }
            catch (Exception error) when (!(error is OutOfMemoryException))
            { return new BackendDiagnostic(diagnostic.Code, diagnostic.Severity, diagnostic.NodeId, diagnostic.Field, diagnostic.Cause + "; diagnostic sink failed: " + error.Message); }
            finally { busy = false; }
        }
        // The conformance host invokes this when a resource request completes.
        internal string TryCompleteResourceFallback(string primaryCause, string fallbackId, bool stale, Action startFallback, out BackendDiagnostic diagnostic)
        {
            Check();
            diagnostic = null;
            if (stale) return "ignored";
            string context = "Resource failure: " + primaryCause + "; fallback: " + fallbackId;
            busy = true;
            try
            {
                if (diagnosticSink == null)
                {
                    diagnostic = new BackendDiagnostic("diagnostic-required", "error", null, "resource", context + "; diagnostic sink required.");
                    return diagnostic.Code;
                }
                try { diagnosticSink.Emit(new BackendDiagnostic("resource-fallback", "warning", null, "resource", fallbackId)); }
                catch (Exception error) when (!(error is OutOfMemoryException))
                {
                    diagnostic = new BackendDiagnostic("diagnostic-sink-failed", "error", null, "resource", context + "; diagnostic sink failed: " + error.Message);
                    return diagnostic.Code;
                }
                startFallback();
                return "retry";
            }
            finally { busy = false; }
        }
        // The conformance host supplies a primary failure and a ready fallback.
        internal bool TryPrepareFontFallback(string primaryCause, string fallbackId, Action measure, out BackendDiagnostic diagnostic)
        {
            Check();
            diagnostic = null;
            string context = "Font failure: " + primaryCause + "; fallback: " + fallbackId;
            busy = true;
            try
            {
                if (diagnosticSink == null)
                {
                    diagnostic = new BackendDiagnostic("diagnostic-required", "error", null, "font", context + "; diagnostic sink required.");
                    return false;
                }
                try
                {
                    diagnosticSink.Emit(new BackendDiagnostic("font-unavailable", "warning", null, "font", primaryCause));
                    diagnosticSink.Emit(new BackendDiagnostic("font-fallback", "warning", null, "font", fallbackId));
                }
                catch (Exception error) when (!(error is OutOfMemoryException))
                {
                    diagnostic = new BackendDiagnostic("diagnostic-sink-failed", "error", null, "font", context + "; diagnostic sink failed: " + error.Message);
                    return false;
                }
                try { measure(); return true; }
                catch (Exception error) when (!(error is OutOfMemoryException))
                {
                    diagnostic = new BackendDiagnostic("text-measure-failed", "error", null, "text", error.Message);
                    return false;
                }
            }
            finally { busy = false; }
        }
        internal Instance(BackendRenderCommand command) { this.command = command; }
        private void Check() { if (owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Wrong thread."); if (busy) throw new InvalidOperationException("Reentrant call."); if (disposed) throw new ObjectDisposedException("Instance"); }
        public void SetState(string key, string value) { Check(); state[key] = value; }
        public string GetState(string key) { Check(); return state.TryGetValue(key, out var value) ? value : null; }
        public void SubmitFrame(IBackendRenderSink sink) { Check(); busy = true; try { sink.Submit(new[] { command }); } finally { busy = false; } }
        public bool TryReplace(Document document, out BackendDiagnostic diagnostic) { Check(); if (!Validate(document, out var next, out diagnostic)) { diagnostic = Report(diagnostic); return false; } command = next; return true; }
        public void Dispose() { if (owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Wrong thread."); if (busy) throw new InvalidOperationException("Reentrant call."); if (disposed) return; disposed = true; state.Clear(); }
    }
}
}
