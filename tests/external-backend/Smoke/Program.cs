using System;
using Microsoft.FSharp.Collections;
using Morph.Core;
using Morph.Core.Backend;

var doc = new Document {
    version = 1, name = "external", viewport = new Viewport { width = 100, height = 50 },
    root = new Node { id = "root", kind = "panel", layout = new Layout { x = 0, y = 0, width = 100, height = 50 }, children = FSharpList<Node>.Empty }
};
IBackend backend = new ExternalBackend.Backend();
// GH-46 AC-16: diagnostic observation is negotiated, not required by IBackend.
if (backend is not IBackendWithDiagnostics diagnosticBackend) throw new InvalidOperationException("External backend must expose optional diagnostic observation.");
if (CSharpConsumer.Consumer.Observe(backend, doc) != "7") throw new InvalidOperationException("C# consumer failed.");
if (FSharpConsumer.Consumer.observe(backend, doc) != "11") throw new InvalidOperationException("F# consumer failed.");
if (backend.TryCreate(doc, new[] { BackendCapabilities.Pointer }, out _, out var diagnostic) || diagnostic.Field != "capability") throw new InvalidOperationException("Required capability was not rejected.");
if (!backend.TryCreate(doc, new[] { BackendCapabilities.Render }, out var instance, out diagnostic)) throw new InvalidOperationException("Creation failed.");
if (instance.TryClickAt(1, 1, out _, out diagnostic) || diagnostic.Field != "pointer") throw new InvalidOperationException("Unsupported input was not diagnosed.");
instance.Dispose();
instance.Dispose();
try { instance.GetState("score"); throw new InvalidOperationException("Disposed instance accepted a call."); } catch (ObjectDisposedException) { }
Console.WriteLine("External C# backend and F#/C# consumers passed.");

// GH-46 AC-17: replay the same language-neutral capability cases as the memory backend.
using (var fixture = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "backend-capabilities.json"))))
{
    foreach (var testCase in fixture.RootElement.EnumerateArray())
    {
        var scope = testCase.GetProperty("scope").GetString();
        if (scope == "tool") continue;
        if (scope != "runtime") throw new InvalidOperationException($"Unknown capability fixture scope: {scope}");
        var requiredJson = testCase.GetProperty("required");
        BackendCapability[] required = null;
        if (requiredJson.ValueKind != System.Text.Json.JsonValueKind.Null)
        {
            var list = new System.Collections.Generic.List<BackendCapability>();
            foreach (var value in requiredJson.EnumerateArray()) list.Add(new BackendCapability(value.GetProperty("name").GetString(), value.GetProperty("version").GetInt32()));
            required = list.ToArray();
        }
        var expected = testCase.GetProperty("expected").GetString();
        var selectedBackend = backend;
        if (testCase.TryGetProperty("renderAvailable", out var renderProperty))
        {
            selectedBackend = new ExternalBackend.Backend(renderProperty.GetBoolean());
        }
        var inputDocument = testCase.TryGetProperty("documentInvalid", out _) ? null : doc;
        var ok = selectedBackend.TryCreate(inputDocument, required, out var candidate, out var result);
        candidate?.Dispose();
        if (ok != (expected == "ok") || (!ok && (result.Code != expected || result.Field != testCase.GetProperty("field").GetString() || result.Severity != testCase.GetProperty("severity").GetString() || string.IsNullOrEmpty(result.Cause) || (testCase.TryGetProperty("cause", out var expectedCause) && result.Cause != expectedCause.GetString()))))
            throw new InvalidOperationException($"{testCase.GetProperty("id").GetString()}: expected {expected}, got {(ok ? "ok" : result.Code)}");
    }
}

// GH-46 AC-16: compare diagnostic observation with the in-memory fixture.
using (var fixture = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "backend-diagnostics.json"))))
{
    foreach (var testCase in fixture.RootElement.EnumerateArray())
    {
        var mode = testCase.GetProperty("sink").GetString();
        var observer = mode == "none" ? null : new DiagnosticObserver(mode == "throw");
        var invalid = new Document { version = 99, name = doc.name, viewport = doc.viewport, root = doc.root };
        var ok = diagnosticBackend.TryCreateWithDiagnostics(invalid, Array.Empty<BackendCapability>(), observer, out var candidate, out var result);
        candidate?.Dispose();
        var calls = observer?.Count ?? 0;
        if (ok || result.Code != testCase.GetProperty("expectedCode").GetString() || result.Field != testCase.GetProperty("field").GetString() || result.Severity != "error" || !result.Cause.Contains(testCase.GetProperty("cause").GetString()) || calls != testCase.GetProperty("emitted").GetInt32())
            throw new InvalidOperationException($"Diagnostic fixture failed: {testCase.GetProperty("id").GetString()} ({result?.Code})");
        if (calls > 0 && observer.Last.Code != "unsupported-version") throw new InvalidOperationException("Unexpected observed diagnostic.");
    }
}

sealed class DiagnosticObserver : IBackendDiagnosticSink
{
    private readonly bool shouldThrow;
    public int Count;
    public BackendDiagnostic Last;
    public DiagnosticObserver(bool shouldThrow) { this.shouldThrow = shouldThrow; }
    public void Emit(BackendDiagnostic diagnostic) { Count++; Last = diagnostic; if (shouldThrow) throw new InvalidOperationException("sink failed"); }
}
