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
            if (capability.Name != BackendCapabilities.Render.Name && capability.Name != BackendCapabilities.Text.Name && capability.Name != BackendCapabilities.Resource.Name) { diagnostic = new BackendDiagnostic("unsupported-capability", "error", null, "capability", capability.Name ?? "<null>"); return false; }
            if (capability.Version != (capability.Name == BackendCapabilities.Text.Name ? BackendCapabilities.Text.Version : capability.Name == BackendCapabilities.Resource.Name ? BackendCapabilities.Resource.Version : BackendCapabilities.Render.Version)) { diagnostic = new BackendDiagnostic("unsupported-capability-version", "error", null, "capability", capability.Name + "@" + capability.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)); return false; }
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
    private sealed class Instance : IBackendInstance, IBackendText, IBackendResources
    {
        private readonly Dictionary<string, string> state = new Dictionary<string, string>();
        private readonly Dictionary<string, ResourceSlot> resourceSlots = new Dictionary<string, ResourceSlot>(StringComparer.Ordinal);
        private BackendRenderCommand command;
        private bool disposed;
        private readonly int owner = Environment.CurrentManagedThreadId;
        private bool busy;
        private int generation;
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
        public IBackendResourceSlot ResourcesFor(string slot)
        {
            Check();
            if (string.IsNullOrEmpty(slot)) throw new ArgumentException("A resource slot is required.", nameof(slot));
            ResourceSlot result;
            if (!resourceSlots.TryGetValue(slot, out result)) { result = new ResourceSlot(this); resourceSlots.Add(slot, result); }
            return result;
        }
        private void CheckResourceCompletion()
        {
            if (owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Wrong thread.");
            if (busy) throw new InvalidOperationException("Reentrant call.");
        }
        private void ResetResources(bool dispose)
        {
            var failures = new List<Exception>();
            foreach (var slot in resourceSlots.Values) { try { slot.Reset(dispose); } catch (Exception error) { failures.Add(error); } }
            if (failures.Count != 0) throw new AggregateException(failures);
        }
        private sealed class ResourceSlot : IBackendResourceSlot
        {
            private readonly Instance owner;
            private readonly System.Runtime.CompilerServices.ConditionalWeakTable<IDisposable, object> released = new System.Runtime.CompilerServices.ConditionalWeakTable<IDisposable, object>();
            private Ticket pending;
            private IDisposable current;
            private string currentId;
            private bool disposed;
            public ResourceSlot(Instance owner) { this.owner = owner; }
            private void Check() { owner.Check(); if (disposed) throw new ObjectDisposedException("ResourceSlot"); }
            private Ticket Validate(IBackendResourceTicket ticket)
            {
                var value = ticket as Ticket;
                if (value == null || !ReferenceEquals(value.Owner, this)) throw new ArgumentException("Ticket belongs to another slot or is invalid.", nameof(ticket));
                return value;
            }
            private Ticket Start(string id, string fallback)
            {
                var ticket = new Ticket(this, id, fallback);
                pending = ticket;
                return ticket;
            }
            private void CancelPending()
            {
                var ticket = pending;
                if (ticket == null) return;
                pending = null;
                owner.busy = true;
                try { ticket.Source.Cancel(); }
                finally { owner.busy = false; ticket.Source.Dispose(); }
            }
            private bool WasReleased(IDisposable lease) { object marker; return released.TryGetValue(lease, out marker); }
            private void Release(IDisposable lease)
            {
                if (WasReleased(lease)) return;
                released.Add(lease, new object());
                owner.busy = true;
                try { lease.Dispose(); } finally { owner.busy = false; }
            }
            private void ReleaseCurrent()
            {
                var old = current;
                current = null; currentId = null;
                if (old != null) Release(old);
            }
            internal void Reset(bool dispose)
            {
                if (dispose) disposed = true;
                try { CancelPending(); } finally { ReleaseCurrent(); }
            }
            public IDisposable Current { get { Check(); return current; } }
            public string CurrentId { get { Check(); return currentId; } }
            public IBackendResourceTicket Begin(string id, string fallbackId)
            {
                Check();
                if (string.IsNullOrEmpty(id)) throw new ArgumentException("A resource ID is required.", nameof(id));
                if (fallbackId != null && fallbackId.Length == 0) throw new ArgumentException("Fallback ID must not be empty.", nameof(fallbackId));
                CancelPending();
                return Start(id, fallbackId);
            }
            public BackendResourceCompletion Cancel()
            {
                Check();
                if (pending == null) return BackendResourceCompletion.Ignored();
                var id = pending.Id;
                CancelPending();
                return BackendResourceCompletion.Rejected(new BackendDiagnostic("resource-cancelled", "warning", null, "resource", id));
            }
            public BackendResourceCompletion CompleteSuccess(IBackendResourceTicket ticket, IDisposable lease)
            {
                owner.CheckResourceCompletion();
                var value = Validate(ticket);
                if (lease == null) throw new ArgumentNullException(nameof(lease));
                if (disposed || !ReferenceEquals(pending, value))
                {
                    if (!ReferenceEquals(current, lease)) Release(lease);
                    return BackendResourceCompletion.Ignored();
                }
                if (WasReleased(lease)) throw new ArgumentException("Resource lease was already released.", nameof(lease));
                pending = null; value.Source.Dispose();
                if (!ReferenceEquals(current, lease))
                {
                    try { ReleaseCurrent(); }
                    catch (Exception previous)
                    {
                        try { Release(lease); } catch (Exception next) { throw new AggregateException(previous, next); }
                        throw;
                    }
                    current = lease;
                }
                currentId = value.Id;
                return BackendResourceCompletion.Applied();
            }
            public BackendResourceCompletion CompleteFailure(IBackendResourceTicket ticket, string cause)
            {
                owner.CheckResourceCompletion();
                var value = Validate(ticket);
                if (disposed || !ReferenceEquals(pending, value)) return BackendResourceCompletion.Ignored();
                pending = null; value.Source.Dispose();
                if (value.Fallback == null) return BackendResourceCompletion.Rejected(new BackendDiagnostic("resource-failed", "error", null, "resource", cause));
                var context = "Resource failure: " + cause + "; fallback: " + value.Fallback;
                if (owner.diagnosticSink == null) return BackendResourceCompletion.Rejected(new BackendDiagnostic("diagnostic-required", "error", null, "resource", context + "; diagnostic sink required."));
                owner.busy = true;
                try
                {
                    try { owner.diagnosticSink.Emit(new BackendDiagnostic("resource-fallback", "warning", null, "resource", value.Fallback)); }
                    catch (Exception error) when (!(error is OutOfMemoryException))
                    { return BackendResourceCompletion.Rejected(new BackendDiagnostic("diagnostic-sink-failed", "error", null, "resource", context + "; diagnostic sink failed: " + error.Message)); }
                }
                finally { owner.busy = false; }
                return BackendResourceCompletion.Retry(Start(value.Fallback, null));
            }
            public BackendResourceCompletion CompleteCancelled(IBackendResourceTicket ticket)
            {
                owner.CheckResourceCompletion();
                var value = Validate(ticket);
                if (disposed || !ReferenceEquals(pending, value)) return BackendResourceCompletion.Ignored();
                CancelPending();
                return BackendResourceCompletion.Rejected(new BackendDiagnostic("resource-cancelled", "warning", null, "resource", value.Id));
            }
            private sealed class Ticket : IBackendResourceTicket
            {
                public readonly ResourceSlot Owner;
                public readonly string Fallback;
                public readonly System.Threading.CancellationTokenSource Source = new System.Threading.CancellationTokenSource();
                public string Id { get; }
                public System.Threading.CancellationToken Cancellation { get; }
                public Ticket(ResourceSlot owner, string id, string fallback) { Owner = owner; Id = id; Fallback = fallback; Cancellation = Source.Token; }
            }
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
        public IBackendTextSession CreateTextSession(IBackendTextHost host, BackendTextPolicy policy, string fallbackFontId)
        {
            Check();
            if (host == null) throw new ArgumentNullException(nameof(host));
            BackendTextPolicy.Create(policy.FontId, policy.Scale, policy.WrapWidth);
            if (fallbackFontId != null && fallbackFontId.Length == 0) throw new ArgumentException("Fallback font ID must not be empty.", nameof(fallbackFontId));
            return new TextSession(this, host, policy, fallbackFontId, generation);
        }
        private sealed class TextSession : IBackendTextSession
        {
            private readonly Instance owner;
            private readonly IBackendTextHost host;
            private readonly BackendTextPolicy policy;
            private readonly string fallback;
            private readonly int generation;
            public TextSession(Instance owner, IBackendTextHost host, BackendTextPolicy policy, string fallback, int generation)
            { this.owner = owner; this.host = host; this.policy = policy; this.fallback = fallback; this.generation = generation; }
            private void Check() { owner.Check(); if (owner.generation != generation) throw new InvalidOperationException("Text session belongs to a previous document."); }
            private bool Ready(string id, out BackendDiagnostic error)
            {
                error = null;
                try
                {
                    owner.busy = true;
                    BackendFontStatus status;
                    string cause;
                    try { status = host.FontStatus(id, out cause); } finally { owner.busy = false; }
                    if (status == BackendFontStatus.Ready) return true;
                    if (status == BackendFontStatus.Pending) error = new BackendDiagnostic("font-pending", "warning", null, "font", id);
                    else if (status == BackendFontStatus.Failed) error = new BackendDiagnostic("font-failed", "error", null, "font", string.IsNullOrEmpty(cause) ? "Unknown font failure." : cause);
                    else error = new BackendDiagnostic("font-status-failed", "error", null, "font", "Unknown font status.");
                    return false;
                }
                catch (Exception exception) when (!(exception is OutOfMemoryException))
                { error = new BackendDiagnostic("font-status-failed", "error", null, "font", exception.Message); return false; }
            }
            public bool TryPrepare(string text, out IBackendPreparedText prepared, out BackendDiagnostic diagnostic)
            {
                Check();
                if (text == null) throw new ArgumentNullException(nameof(text));
                prepared = null;
                var selected = policy;
                var ready = Ready(policy.FontId, out diagnostic);
                string primaryCause = null;
                var usingFallback = false;
                if (!ready && diagnostic.Code == "font-failed" && fallback != null)
                {
                    primaryCause = diagnostic.Cause;
                    usingFallback = true;
                    if (!Ready(fallback, out diagnostic)) return false;
                    selected = BackendTextPolicy.Create(fallback, policy.Scale, policy.WrapWidth);
                }
                else if (!ready) return false;
                BackendTextSize size = default;
                if (usingFallback)
                {
                    if (!owner.TryPrepareFontFallback(primaryCause, fallback, () => size = host.Measure(selected, text), out diagnostic)) return false;
                }
                else
                {
                    try { owner.busy = true; try { size = host.Measure(selected, text); } finally { owner.busy = false; } }
                    catch (Exception error) when (!(error is OutOfMemoryException)) { diagnostic = new BackendDiagnostic("text-measure-failed", "error", null, "text", error.Message); return false; }
                }
                if (!Finite(size.Width) || size.Width < 0 || !Finite(size.Height) || size.Height < 0)
                { diagnostic = new BackendDiagnostic("invalid-text-metrics", "error", null, "text", "Measured dimensions must be finite and nonnegative."); return false; }
                prepared = new Token(this, selected, text, size);
                diagnostic = null;
                return true;
            }
            public bool TryDraw(IBackendPreparedText prepared, out BackendDiagnostic diagnostic)
            {
                Check();
                var token = prepared as Token;
                if (token == null || !ReferenceEquals(token.Owner, this)) throw new ArgumentException("Text belongs to another session.", nameof(prepared));
                if (!Ready(token.Policy.FontId, out diagnostic)) return false;
                try { owner.busy = true; try { host.Draw(token.Policy, token.Text, token.Size); } finally { owner.busy = false; } diagnostic = null; return true; }
                catch (Exception error) when (!(error is OutOfMemoryException)) { diagnostic = new BackendDiagnostic("text-draw-failed", "error", null, "text", error.Message); return false; }
            }
            private sealed class Token : IBackendPreparedText
            {
                public readonly TextSession Owner;
                public readonly BackendTextPolicy Policy;
                public readonly string Text;
                public readonly BackendTextSize Size;
                public Token(TextSession owner, BackendTextPolicy policy, string text, BackendTextSize size) { Owner = owner; Policy = policy; Text = text; Size = size; }
            }
        }
        internal Instance(BackendRenderCommand command) { this.command = command; }
        private void Check() { if (owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Wrong thread."); if (busy) throw new InvalidOperationException("Reentrant call."); if (disposed) throw new ObjectDisposedException("Instance"); }
        public void SetState(string key, string value) { Check(); state[key] = value; }
        public string GetState(string key) { Check(); return state.TryGetValue(key, out var value) ? value : null; }
        public void SubmitFrame(IBackendRenderSink sink) { Check(); busy = true; try { sink.Submit(new[] { command }); } finally { busy = false; } }
        public bool TryReplace(Document document, out BackendDiagnostic diagnostic) { Check(); if (!Validate(document, out var next, out diagnostic)) { diagnostic = Report(diagnostic); return false; } ResetResources(false); command = next; generation++; return true; }
        public void Dispose() { if (owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Wrong thread."); if (busy) throw new InvalidOperationException("Reentrant call."); if (disposed) return; disposed = true; generation++; state.Clear(); ResetResources(true); }
    }
}
}
