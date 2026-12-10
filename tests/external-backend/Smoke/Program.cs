using System;
using Microsoft.FSharp.Collections;
using Morph.Core;
using Morph.Core.Backend;

var doc = new Document {
    version = 1, name = "external", viewport = new Viewport { width = 100, height = 50 },
    root = new Node { id = "root", kind = "panel", layout = new Layout { x = 0, y = 0, width = 100, height = 50 }, children = FSharpList<Node>.Empty }
};
IBackend backend = new ExternalBackend.Backend();
// GH-46 AC-11: public memory adapter is consumed through both language packages.
foreach (var memory in new[] { CSharpConsumer.Consumer.CreateMemoryBackend(), FSharpConsumer.Consumer.createMemoryBackend() })
{
    if (CSharpConsumer.Consumer.Observe(memory, doc) != "7") throw new InvalidOperationException("C# memory consumer failed.");
    if (FSharpConsumer.Consumer.observe(memory, doc) != "11") throw new InvalidOperationException("F# memory consumer failed.");
    if (FSharpConsumer.Consumer.observeDiagnostics(memory, doc) != "invalid-document") throw new InvalidOperationException("Memory diagnostic consumer failed.");
}

if (!CSharpConsumer.Consumer.ObserveRenderValues() || !FSharpConsumer.Consumer.observeRenderValues()) throw new InvalidOperationException("Render value consumers failed.");
// GH-46 AC-16: diagnostic observation is negotiated, not required by IBackend.
if (backend is not IBackendWithDiagnostics diagnosticBackend) throw new InvalidOperationException("External backend must expose optional diagnostic observation.");
if (CSharpConsumer.Consumer.Observe(backend, doc) != "7") throw new InvalidOperationException("C# consumer failed.");
if (FSharpConsumer.Consumer.observe(backend, doc) != "11") throw new InvalidOperationException("F# consumer failed.");
if (FSharpConsumer.Consumer.observeDiagnostics(backend, doc) != "invalid-document") throw new InvalidOperationException("F# diagnostic consumer failed.");
if (backend.TryCreate(doc, new[] { BackendCapabilities.Pointer }, out _, out var diagnostic) || diagnostic.Field != "capability") throw new InvalidOperationException("Required capability was not rejected.");
if (!backend.TryCreate(doc, new[] { BackendCapabilities.Render }, out var instance, out diagnostic)) throw new InvalidOperationException("Creation failed.");
if (instance is IBackendInput) throw new InvalidOperationException("Render-only backend unexpectedly exposes input.");
instance.Dispose();
instance.Dispose();
try { instance.GetState("score"); throw new InvalidOperationException("Disposed instance accepted a call."); } catch (ObjectDisposedException) { }
Console.WriteLine("External C# backend and F#/C# consumers passed.");

// GH-46 AC-3: overflowing rectangle endpoints fail before a frame is produced.
foreach (bool horizontal in new[] { true, false })
{
    var geometry = new Layout { x = horizontal ? 1e308 : 0, y = horizontal ? 0 : 1e308, width = horizontal ? 1e308 : 1, height = horizontal ? 1 : 1e308 };
    var invalidNode = new Node { id = "root", kind = "panel", layout = geometry, children = FSharpList<Node>.Empty };
    var invalidDocument = new Document { version = 1, name = "overflow", viewport = new Viewport { width = 100, height = 50 }, root = invalidNode };
    var field = horizontal ? "layout.width" : "layout.height";
    if (backend.TryCreate(invalidDocument, Array.Empty<BackendCapability>(), out var candidate, out var failure) || candidate != null || failure.Code != "invalid-document" || failure.Field != field || failure.NodeId != "root") throw new InvalidOperationException("Overflowing external geometry was accepted.");
    if (!backend.TryCreate(doc, Array.Empty<BackendCapability>(), out var stable, out var creationError)) throw new InvalidOperationException(creationError.Code);
    using (stable)
    {
        stable.SetState("score", "before");
        if (stable.TryReplace(invalidDocument, out failure) || failure.Code != "invalid-document" || failure.Field != field || stable.GetState("score") != "before") throw new InvalidOperationException("Overflowing replacement changed state.");
    }
}

// GH-46 AC-3: replay the render fixture against the independent limited backend.
using (var renderFixture = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "backend-render.json"))))
{
    foreach (var testCase in renderFixture.RootElement.EnumerateArray())
    {
        string background = testCase.GetProperty("background").GetString(), image = testCase.GetProperty("image").GetString(), tint = testCase.GetProperty("tint").GetString(), color = testCase.GetProperty("color").GetString();
        var sliceValue = testCase.GetProperty("slice");
        double[] slice = null;
        if (sliceValue.ValueKind != System.Text.Json.JsonValueKind.Null)
        {
            slice = new double[sliceValue.GetArrayLength()]; int n = 0;
            foreach (var item in sliceValue.EnumerateArray()) slice[n++] = item.GetDouble();
        }
        bool hasExtra = testCase.TryGetProperty("extra", out var extra);
        bool clip = hasExtra && extra.TryGetProperty("clip", out var clipValue) && clipValue.GetBoolean();
        double? fontSize = hasExtra && extra.TryGetProperty("fontSize", out var fontValue) ? fontValue.GetDouble() : null;
        string horizontal = hasExtra && extra.TryGetProperty("textAlign", out var horizontalValue) ? horizontalValue.GetString() : null;
        string vertical = hasExtra && extra.TryGetProperty("verticalAlign", out var verticalValue) ? verticalValue.GetString() : null;
        string binding = hasExtra && extra.TryGetProperty("bind", out var bindingValue) ? bindingValue.GetString() : null;
        string action = hasExtra && extra.TryGetProperty("event", out var eventValue) ? eventValue.GetString() : null;
        string text = hasExtra && extra.TryGetProperty("text", out var textValue) ? textValue.GetString() : null;
        string icon = hasExtra && extra.TryGetProperty("icon", out var iconValue) ? iconValue.GetString() : null;
        var style = background == null && image == null && tint == null && color == null && slice == null && !clip && !fontSize.HasValue && horizontal == null && vertical == null ? null : new Style { background = background, image = image, imageTint = tint, color = color, imageSlice = slice, clip = clip, fontSize = fontSize, textAlign = horizontal, verticalAlign = vertical };
        var node = new Node { id = "root", kind = "panel", layout = new Layout { x = 0, y = 0, width = 100, height = 80 }, children = FSharpList<Node>.Empty, style = style, bind = binding == null ? null : new Binding { text = binding }, events = action == null ? null : new Events { click = action }, text = text, icon = icon };
        var renderDocument = new Document { version = 1, name = "render", viewport = new Viewport { width = 100, height = 80 }, root = node };
        bool ok = backend.TryCreate(renderDocument, Array.Empty<BackendCapability>(), out var renderInstance, out var result);
        string expected = testCase.GetProperty("expectedExternal").GetString();
        var expectedField = testCase.GetProperty("expectedField").GetString();
        if (ok != (expected == "ok") || (!ok && (renderInstance != null || result.Code != expected || result.Severity != "error" || result.NodeId != "root" || result.Field != expectedField || result.Cause != "Unsupported render feature: " + expectedField + "."))) throw new InvalidOperationException("Render fixture rejection differs: " + testCase.GetProperty("id").GetString());
        if (!ok)
        {
            if (!backend.TryCreate(doc, Array.Empty<BackendCapability>(), out var oldInstance, out var oldError)) throw new InvalidOperationException(oldError.Code);
            using (oldInstance)
            {
                oldInstance.SetState("score", "before");
                if (oldInstance.TryReplace(renderDocument, out var replaceError) || replaceError.Code != expected || replaceError.NodeId != "root" || replaceError.Field != expectedField || replaceError.Cause != "Unsupported render feature: " + expectedField + "." || oldInstance.GetState("score") != "before") throw new InvalidOperationException("Rejected replacement lost its diagnostic or state.");
                var oldSink = new RenderObserver(); oldInstance.SubmitFrame(oldSink);
                if (oldSink.Commands.Length != 1 || oldSink.Commands[0].Bounds.Height != 50) throw new InvalidOperationException("Rejected replacement changed the frame.");
            }
        }
        if (ok)
        {
            using (renderInstance)
            {
                var sink = new RenderObserver(); renderInstance.SubmitFrame(sink);
                if (sink.Commands.Length != 1 || sink.Commands[0].Kind != "panel" || sink.Commands[0].Bounds.Width != 100 || sink.Commands[0].Clip.Height != 80 || !sink.Commands[0].Visible || sink.Commands[0].Background != background || sink.Commands[0].Image.Source != image || sink.Commands[0].Image.Tint != tint || sink.Commands[0].Image.Slice.HasValue || sink.Commands[0].Text.Color != color) throw new InvalidOperationException("Render fixture command differs.");
            }
        }
    }
}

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
        if (testCase.GetProperty("operation").GetString() != "create") continue;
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

// GH-46 AC-16: replay observable fallback outcomes in the independent backend.
using (var fixture = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "backend-diagnostics.json"))))
{
    foreach (var testCase in fixture.RootElement.EnumerateArray())
    {
        if (testCase.GetProperty("operation").GetString() != "font-fallback") continue;
        var mode = testCase.GetProperty("sink").GetString();
        var observer = mode == "none" ? null : new DiagnosticObserver(false);
        if (observer != null) observer.OnEmit = () => { if ((mode == "throw-first" && observer.Count == 1) || (mode == "throw-second" && observer.Count == 2)) throw new InvalidOperationException("sink failed"); };
        if (!diagnosticBackend.TryCreateWithDiagnostics(doc, Array.Empty<BackendCapability>(), observer, out var fallbackInstance, out var creationError)) throw new InvalidOperationException(creationError.Code);
        var method = fallbackInstance.GetType().GetMethod("TryPrepareFontFallback", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        if (method == null) throw new InvalidOperationException("External backend must implement observable font fallback.");
        var measured = 0;
        var invokeArgs = new object[] { testCase.GetProperty("primaryCause").GetString(), testCase.GetProperty("fallbackId").GetString(), (Action)(() => measured++), null };
        var ok = (bool)method.Invoke(fallbackInstance, invokeArgs);
        fallbackInstance.Dispose();
        var result = (BackendDiagnostic)invokeArgs[3];
        var expected = testCase.GetProperty("expectedCode").GetString();
        if (ok != (expected == "ok") || (!ok && (result.Code != expected || result.Field != "font" || result.Severity != "error" || !result.Cause.Contains(testCase.GetProperty("primaryCause").GetString()) || !result.Cause.Contains(testCase.GetProperty("fallbackId").GetString()))) || measured != testCase.GetProperty("measured").GetInt32())
            throw new InvalidOperationException($"Font fixture failed: {testCase.GetProperty("id").GetString()}");
        var expectedCodes = new System.Collections.Generic.List<string>();
        foreach (var code in testCase.GetProperty("emittedCodes").EnumerateArray()) expectedCodes.Add(code.GetString());
        var actualCodes = observer?.Codes ?? new System.Collections.Generic.List<string>();
        if (observer != null && observer.Severities.Exists(severity => severity != "warning")) throw new InvalidOperationException("Font diagnostic severity differs.");
        if (!System.Linq.Enumerable.SequenceEqual(expectedCodes, actualCodes)) throw new InvalidOperationException("Font diagnostic order differs.");
    }
}

// GH-46 AC-16: replay the request-completion resource fallback contract.
using (var fixture = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "backend-diagnostics.json"))))
{
    foreach (var testCase in fixture.RootElement.EnumerateArray())
    {
        if (testCase.GetProperty("operation").GetString() != "resource-fallback") continue;
        var mode = testCase.GetProperty("sink").GetString();
        var observer = mode == "none" ? null : new DiagnosticObserver(false);
        if (observer != null) observer.OnEmit = () => { if (mode == "throw-first") throw new InvalidOperationException("sink failed"); };
        if (!diagnosticBackend.TryCreateWithDiagnostics(doc, Array.Empty<BackendCapability>(), observer, out var resourceInstance, out var creationError)) throw new InvalidOperationException(creationError.Code);
        var method = resourceInstance.GetType().GetMethod("TryCompleteResourceFallback", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        if (method == null) throw new InvalidOperationException("External backend must implement observable resource completion fallback.");
        var started = 0;
        var invokeArgs = new object[] { testCase.GetProperty("primaryCause").GetString(), testCase.GetProperty("fallbackId").GetString(), testCase.GetProperty("stale").GetBoolean(), (Action)(() => started++), null };
        var outcome = (string)method.Invoke(resourceInstance, invokeArgs);
        resourceInstance.Dispose();
        var result = (BackendDiagnostic)invokeArgs[4];
        var expected = testCase.GetProperty("expectedCode").GetString();
        if (outcome != expected || started != testCase.GetProperty("started").GetInt32() || ((expected != "retry" && expected != "ignored") && result == null) || (result != null && (result.Code != expected || result.Field != "resource" || result.Severity != "error" || !result.Cause.Contains(testCase.GetProperty("primaryCause").GetString()) || !result.Cause.Contains(testCase.GetProperty("fallbackId").GetString()))))
            throw new InvalidOperationException($"Resource fixture failed: {testCase.GetProperty("id").GetString()}");
        var expectedCodes = new System.Collections.Generic.List<string>();
        foreach (var code in testCase.GetProperty("emittedCodes").EnumerateArray()) expectedCodes.Add(code.GetString());
        var actualCodes = observer?.Codes ?? new System.Collections.Generic.List<string>();
        if (observer != null && observer.Severities.Exists(severity => severity != "warning")) throw new InvalidOperationException("Resource diagnostic severity differs.");
        if (!System.Linq.Enumerable.SequenceEqual(expectedCodes, actualCodes)) throw new InvalidOperationException("Resource diagnostic order differs.");
    }
}

// GH-46 AC-16: callback reentry is rejected and replacement failures preserve state.
{
    var observer = new DiagnosticObserver(false);
    if (!diagnosticBackend.TryCreateWithDiagnostics(doc, Array.Empty<BackendCapability>(), observer, out var observedInstance, out var result)) throw new InvalidOperationException("Diagnostic creation failed.");
    observedInstance.SetState("score", "old");
    var wrongThreadRejected = false;
    var otherThread = new System.Threading.Thread(() => { try { observedInstance.TryReplace(null, out _); } catch (InvalidOperationException) { wrongThreadRejected = true; } });
    otherThread.Start();
    otherThread.Join();
    if (!wrongThreadRejected || observer.Count != 0) throw new InvalidOperationException("Cross-thread diagnostic callback was not rejected.");
    var blocked = false;
    observer.OnEmit = () => { try { observedInstance.GetState("score"); } catch (InvalidOperationException) { blocked = true; } };
    if (observedInstance.TryReplace(null, out result) || result.Code != "invalid-document" || !blocked || observer.Count != 1 || observedInstance.GetState("score") != "old")
        throw new InvalidOperationException("Replacement diagnostic reentry was not handled.");
    observedInstance.Dispose();
    if (observer.Count != 1) throw new InvalidOperationException("Sink was called after disposal.");
}
{
    var observer = new DiagnosticObserver(true);
    if (!diagnosticBackend.TryCreateWithDiagnostics(doc, Array.Empty<BackendCapability>(), observer, out var observedInstance, out var result)) throw new InvalidOperationException("Diagnostic creation failed.");
    observedInstance.SetState("score", "old");
    if (observedInstance.TryReplace(null, out result) || result.Code != "invalid-document" || !result.Cause.Contains("sink failed") || observedInstance.GetState("score") != "old" || observer.Count != 1)
        throw new InvalidOperationException("Sink failure lost the replacement diagnostic or changed state.");
    observedInstance.Dispose();
}

// GH-46 AC-4: replay input through an independently implemented backend.
{
    var inputBackendType = typeof(ExternalBackend.Backend).Assembly.GetType("ExternalBackend.InputBackend");
    if (inputBackendType == null) throw new InvalidOperationException("External input backend is missing.");
    var inputBackend = (IBackend)Activator.CreateInstance(inputBackendType);
    var button = new Node { id = "button", kind = "button", layout = new Layout { x = 0, y = 0, width = 50, height = 30 }, events = new Events { click = "activate" }, children = FSharpList<Node>.Empty };
    var panel = new Node { id = "root", kind = "panel", layout = new Layout { x = 0, y = 0, width = 100, height = 80 }, children = ListModule.OfSeq(new[] { button }) };
    var inputDoc = new Document { version = 1, name = "input-fixture", viewport = new Viewport { width = 100, height = 80 }, root = panel };
    foreach (bool horizontal in new[] { true, false })
    {
        var geometry = new Layout { x = horizontal ? 1e308 : 0, y = horizontal ? 0 : 1e308, width = horizontal ? 1e308 : 1, height = horizontal ? 1 : 1e308 };
        var invalidButton = new Node { id = "button", kind = "button", layout = geometry, events = new Events { click = "activate" }, children = FSharpList<Node>.Empty };
        var invalidPanel = new Node { id = "root", kind = "panel", layout = new Layout { width = 100, height = 80 }, children = ListModule.OfSeq(new[] { invalidButton }) };
        var invalidInputDoc = new Document { version = 1, name = "overflow", viewport = new Viewport { width = 100, height = 80 }, root = invalidPanel };
        if (inputBackend.TryCreate(invalidInputDoc, Array.Empty<BackendCapability>(), out var invalid, out var inputError) || invalid != null || inputError.Code != "invalid-document") throw new InvalidOperationException("Overflowing input geometry was accepted.");
        if (!inputBackend.TryCreate(inputDoc, Array.Empty<BackendCapability>(), out var stableInput, out inputError)) throw new InvalidOperationException(inputError.Code);
        using (stableInput)
        {
            stableInput.SetState("score", "before");
            if (stableInput.TryReplace(invalidInputDoc, out inputError) || inputError.Code != "invalid-document" || stableInput.GetState("score") != "before") throw new InvalidOperationException("Overflowing input replacement changed state.");
        }
    }
    if (CSharpConsumer.Consumer.ObserveInput(inputBackend, inputDoc) != "activate,activate") throw new InvalidOperationException("C# input consumer failed.");
    if (FSharpConsumer.Consumer.observeInput(inputBackend, inputDoc) != "activate,activate") throw new InvalidOperationException("F# input consumer failed.");
    var memoryButton = new Node { id = "button", kind = "button", text = "", layout = new Layout { x = 0, y = 0, width = 50, height = 30 }, events = new Events { click = "activate" }, children = FSharpList<Node>.Empty };
    var memoryPanel = new Node { id = "root", kind = "panel", layout = new Layout { x = 0, y = 0, width = 100, height = 80 }, children = ListModule.OfSeq(new[] { memoryButton }) };
    var memoryInputDoc = new Document { version = 1, name = "memory-input", viewport = new Viewport { width = 100, height = 80 }, root = memoryPanel };
    foreach (var memory in new[] { CSharpConsumer.Consumer.CreateMemoryBackend(), FSharpConsumer.Consumer.createMemoryBackend() })
    {
        if (CSharpConsumer.Consumer.ObserveInput(memory, memoryInputDoc) != "activate,activate") throw new InvalidOperationException("C# memory input consumer failed.");
        if (FSharpConsumer.Consumer.observeInput(memory, memoryInputDoc) != "activate,activate") throw new InvalidOperationException("F# memory input consumer failed.");
    }
    foreach (var missing in new[] { (BackendCapabilities.Pointer, false, true), (BackendCapabilities.KeyboardActivate, true, false) })
    {
        var limited = (IBackend)Activator.CreateInstance(inputBackendType, missing.Item2, missing.Item3);
        if (limited.TryCreate(inputDoc, new[] { missing.Item1 }, out var rejected, out var error) || rejected != null || error.Code != "unsupported-capability" || error.Field != "capability" || error.Cause != missing.Item1.Name) throw new InvalidOperationException("Unavailable required input was not rejected.");
    }
    using var fixture = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "backend-input.json")));
    foreach (var testCase in fixture.RootElement.EnumerateArray())
    {
        bool pointer = !testCase.TryGetProperty("pointerAvailable", out var pointerProperty) || pointerProperty.GetBoolean();
        bool keyboard = !testCase.TryGetProperty("keyboardAvailable", out var keyboardProperty) || keyboardProperty.GetBoolean();
        var fixtureBackend = (IBackend)Activator.CreateInstance(inputBackendType, pointer, keyboard);
        if (!fixtureBackend.TryCreate(inputDoc, Array.Empty<BackendCapability>(), out var candidate, out var creationError)) throw new InvalidOperationException(creationError.Code);
        using (candidate)
        {
            if (candidate is not IBackendInput input) throw new InvalidOperationException("Negotiated input is unavailable.");
            if (input.Supports(BackendCapabilities.Pointer) != pointer || input.Supports(BackendCapabilities.KeyboardActivate) != keyboard || input.SupportsKey("Enter") != keyboard || input.SupportsKey("Escape") || input.SupportsKey(null) || input.Supports(new BackendCapability(BackendCapabilities.Pointer.Name, 2)) || input.Supports(default)) throw new InvalidOperationException("Input support query differs.");
            var actionList = new System.Collections.Generic.List<BackendInput>();
            foreach (var item in testCase.GetProperty("actions").EnumerateArray())
            {
                var kind = item.GetProperty("kind").GetString();
                actionList.Add(kind == "pointer" ? BackendInput.PointerClick(Coordinate(item.GetProperty("x")), Coordinate(item.GetProperty("y"))) : kind == "key" ? BackendInput.KeyDown(item.GetProperty("key").GetString()) : default);
            }
            var actions = actionList.ToArray();
            var output = new BackendEvent[testCase.GetProperty("capacity").GetInt32()];
            for (int i = 0; i < output.Length; i++) output[i] = new BackendEvent("sentinel", "unchanged");
            var ok = input.TryDispatch(actions, output, out var count, out var result);
            var expected = testCase.GetProperty("result").GetString();
            if (ok != (expected == "ok") || count != testCase.GetProperty("count").GetInt32() || (!ok && (result.Code != expected || result.Severity != "error" || result.Field != testCase.GetProperty("field").GetString() || !result.Cause.Contains(testCase.GetProperty("cause").GetString())))) throw new InvalidOperationException($"Input outcome differs: {testCase.GetProperty("id").GetString()}");
            var hasFailureIndex = testCase.TryGetProperty("failureIndex", out var failureIndex);
            if (!ok && hasFailureIndex && !result.Cause.EndsWith($" (input[{failureIndex.GetInt32()}])")) throw new InvalidOperationException("Input failure index differs.");
            if (!ok && expected == "unsupported-key" && result.Cause != $"Unsupported key. (input[{failureIndex.GetInt32()}])") throw new InvalidOperationException("Key input leaked into diagnostic cause.");
            var expectedFocus = testCase.GetProperty("focus").ValueKind == System.Text.Json.JsonValueKind.Null ? null : testCase.GetProperty("focus").GetString();
            if (input.FocusedId != expectedFocus) throw new InvalidOperationException("Input focus differs.");
            if (!ok) { foreach (var item in output) if (item.Id != "sentinel") throw new InvalidOperationException("Failed input changed the output buffer."); }
            else
            {
                var expectedEvents = testCase.GetProperty("events");
                if (expectedEvents.GetArrayLength() != count) throw new InvalidOperationException("Input event count differs.");
                for (int i = count; i < output.Length; i++) if (output[i].Id != "sentinel") throw new InvalidOperationException("Unused input buffer changed.");
                for (int i = 0; i < count; i++) if (output[i].Id != expectedEvents[i].GetProperty("id").GetString() || output[i].Event != expectedEvents[i].GetProperty("event").GetString()) throw new InvalidOperationException("Input events differ.");
            }
            if (expected == "buffer-too-small")
            {
                var retry = new BackendEvent[count];
                if (!input.TryDispatch(actions, retry, out var written, out result) || written != count || input.FocusedId != "button") throw new InvalidOperationException("Input retry failed.");
                foreach (var item in retry) if (item.Id != "button" || item.Event != "activate") throw new InvalidOperationException("Input retry event differs.");
            }
        }
    }
    // GH-46 AC-4: lifecycle checks for the optional input interface.
    if (!inputBackend.TryCreate(inputDoc, Array.Empty<BackendCapability>(), out var lifetimeInstance, out var lifetimeError)) throw new InvalidOperationException(lifetimeError.Code);
    var lifetimeInput = (IBackendInput)lifetimeInstance;
    var lifetimeEvents = new BackendEvent[1];
    if (!lifetimeInput.TryDispatch(new[] { BackendInput.PointerClick(1, 1) }, lifetimeEvents, out _, out lifetimeError)) throw new InvalidOperationException("Input focus setup failed.");
    if (lifetimeInstance.TryReplace(null, out lifetimeError) || lifetimeInput.FocusedId != "button") throw new InvalidOperationException("Rejected replacement changed focus.");
    if (!lifetimeInstance.TryReplace(inputDoc, out lifetimeError) || lifetimeInput.FocusedId != null) throw new InvalidOperationException("Successful replacement did not clear focus.");
    if (!lifetimeInput.TryDispatch(new[] { BackendInput.PointerClick(1, 1) }, lifetimeEvents, out _, out lifetimeError)) throw new InvalidOperationException("Input focus reset failed.");
    var wrongThreadRejected = false;
    var worker = new System.Threading.Thread(() => { try { _ = lifetimeInput.FocusedId; } catch (InvalidOperationException) { wrongThreadRejected = true; } });
    worker.Start(); worker.Join();
    if (!wrongThreadRejected) throw new InvalidOperationException("Input accepted another thread.");
    lifetimeInstance.Dispose();
    try { _ = lifetimeInput.FocusedId; throw new InvalidOperationException("Disposed input remained available."); } catch (ObjectDisposedException) { }
    var untouched = new[] { new BackendEvent("sentinel", "unchanged") };
    try { lifetimeInput.TryDispatch(new[] { BackendInput.PointerClick(1, 1) }, untouched, out _, out _); throw new InvalidOperationException("Disposed input accepted a batch."); } catch (ObjectDisposedException) { }
    if (untouched[0].Id != "sentinel") throw new InvalidOperationException("Disposed input changed the buffer.");
    // GH-46 AC-17: the input-capable example must also honor capability negotiation.
    using var capabilityFixture = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "backend-capabilities.json")));
    foreach (var testCase in capabilityFixture.RootElement.EnumerateArray())
    {
        if (testCase.GetProperty("scope").GetString() != "runtime" || testCase.GetProperty("id").GetString() == "missing-base-render") continue;
        var requirementsJson = testCase.GetProperty("required");
        BackendCapability[] requirements = null;
        if (requirementsJson.ValueKind != System.Text.Json.JsonValueKind.Null)
        {
            var items = new System.Collections.Generic.List<BackendCapability>();
            foreach (var item in requirementsJson.EnumerateArray()) items.Add(new BackendCapability(item.GetProperty("name").GetString(), item.GetProperty("version").GetInt32()));
            requirements = items.ToArray();
        }
        var candidateDoc = testCase.TryGetProperty("documentInvalid", out _) ? null : inputDoc;
        var ok = inputBackend.TryCreate(candidateDoc, requirements, out var candidate, out var error);
        candidate?.Dispose();
        var expected = testCase.GetProperty("expected").GetString();
        if (ok != (expected == "ok") || (!ok && (error.Code != expected || error.Field != testCase.GetProperty("field").GetString())))
            throw new InvalidOperationException($"Input backend capability differs: {testCase.GetProperty("id").GetString()} ({error?.Code})");
    }
}

static double Coordinate(System.Text.Json.JsonElement value) => value.ValueKind == System.Text.Json.JsonValueKind.String ? (value.GetString() == "NaN" ? double.NaN : double.PositiveInfinity) : value.GetDouble();

sealed class RenderObserver : IBackendRenderSink
{
    public BackendRenderCommand[] Commands = Array.Empty<BackendRenderCommand>();
    public void Submit(ReadOnlySpan<BackendRenderCommand> commands) { Commands = commands.ToArray(); }
}

sealed class DiagnosticObserver : IBackendDiagnosticSink
{
    private readonly bool shouldThrow;
    public int Count;
    public BackendDiagnostic Last;
    public readonly System.Collections.Generic.List<string> Codes = new System.Collections.Generic.List<string>();
    public readonly System.Collections.Generic.List<string> Severities = new System.Collections.Generic.List<string>();
    public Action OnEmit;
    public DiagnosticObserver(bool shouldThrow) { this.shouldThrow = shouldThrow; }
    public void Emit(BackendDiagnostic diagnostic) { Count++; Last = diagnostic; Codes.Add(diagnostic.Code); Severities.Add(diagnostic.Severity); OnEmit?.Invoke(); if (shouldThrow) throw new InvalidOperationException("sink failed"); }
}
