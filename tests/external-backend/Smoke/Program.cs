using System;
using Microsoft.FSharp.Collections;
using Morph.Core;
using Morph.Core.Backend;
using Morph.Backend.Conformance;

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
// GH-46 AC-11: both package consumers expose a text service example.
foreach (var candidate in new IBackend[] { new InMemoryBackend(), backend })
    if (!CSharpConsumer.Consumer.ObserveText(candidate, doc) || !FSharpConsumer.Consumer.observeText(candidate, doc)) throw new InvalidOperationException("Text consumer example failed.");
// GH-46 AC-5, AC-11: independently implemented text capability is publicly negotiable.
foreach (var candidate in new IBackend[] { new InMemoryBackend(), backend })
{
    if (!candidate.TryCreate(doc, new[] { BackendCapabilities.Text }, out var textInstance, out var textError))
        throw new InvalidOperationException("Text negotiation failed: " + textError?.Code);
    using (textInstance) if (textInstance is not IBackendText) throw new InvalidOperationException("Negotiated text interface is absent.");
}
// GH-46 AC-11: resource service examples exist in both package consumers.
foreach (var candidate in new IBackend[] { new InMemoryBackend(), backend })
    if (!CSharpConsumer.Consumer.ObserveResource(candidate, doc) || !FSharpConsumer.Consumer.observeResource(candidate, doc)) throw new InvalidOperationException("Resource consumer example failed.");
// GH-46 AC-6, AC-11: both independent and in-memory resource services negotiate publicly.
foreach (var candidate in new IBackend[] { new InMemoryBackend(), backend })
{
    if (!candidate.TryCreate(doc, new[] { BackendCapabilities.Resource }, out var resourceInstance, out var resourceError))
        throw new InvalidOperationException("Resource negotiation failed: " + resourceError?.Code);
    using (resourceInstance) if (resourceInstance is not IBackendResources) throw new InvalidOperationException("Negotiated resource interface is absent.");
}
// GH-46 AC-6, AC-7: an absent host failure cause still produces an actionable diagnostic.
foreach (var candidate in new IBackend[] { new InMemoryBackend(), backend })
{
    if (!candidate.TryCreate(doc, new[] { BackendCapabilities.Resource }, out var resourceInstance, out var resourceError)) throw new InvalidOperationException(resourceError?.Code);
    using (resourceInstance)
    {
        var slot = ((IBackendResources)resourceInstance).ResourcesFor("missing");
        var result = slot.CompleteFailure(slot.Begin("missing-id", null), null);
        if (result.Outcome != BackendResourceOutcome.Rejected || result.Diagnostic?.Code != "resource-failed" || string.IsNullOrEmpty(result.Diagnostic.Cause)) throw new InvalidOperationException("Resource failure cause was lost.");
    }
}
// GH-46 AC-5: a null host failure cause still requires an observed fallback.
foreach (var candidate in new IBackendWithDiagnostics[] { new InMemoryBackend(), diagnosticBackend })
{
    var observer = new DiagnosticObserver(false);
    if (!candidate.TryCreateWithDiagnostics(doc, new[] { BackendCapabilities.Text }, observer, out var textInstance, out var textError)) throw new InvalidOperationException(textError?.Code);
    using (textInstance)
    {
        var host = new NullCauseTextHost();
        var session = ((IBackendText)textInstance).CreateTextSession(host, BackendTextPolicy.Create("primary", 1, 20), "fallback");
        if (!session.TryPrepare("hello", out var prepared, out textError) || prepared == null || host.Measured != 1 || observer.Codes.Count != 2 || observer.Codes[0] != "font-unavailable" || observer.Codes[1] != "font-fallback" || string.IsNullOrEmpty(observer.Causes[0])) throw new InvalidOperationException("Null cause omitted fallback warnings or their cause.");
    }
}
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

// GH-46 AC-11: run one reusable suite against independent external implementations and memory.
{
    var directory = AppContext.BaseDirectory;
    var profiles = new[] {
        new BackendProfile(new InMemoryBackend(), () => ConformanceDocument(true, true), true, true, true, true, Text: true, Resource: true),
        new BackendProfile(new ExternalBackend.Backend(), () => ConformanceDocument(false, false), false, false, true, true, item => item.GetProperty("expectedField").GetString(), Text: true, Resource: true),
        new BackendProfile(new ExternalBackend.InputBackend(), () => ConformanceDocument(true, false), true, true, false, false),
        new BackendProfile(new ExternalBackend.InputBackend(false, true), () => ConformanceDocument(true, false), false, true, false, false),
        new BackendProfile(new ExternalBackend.InputBackend(true, false), () => ConformanceDocument(true, false), true, false, false, false),
        new BackendProfile(new ExtendedBackend(), () => ConformanceDocument(false, false), false, false, false, false, AdditionalCapabilities: new[] { new BackendCapability("ext.example.sparkle", 1) }),
        new BackendProfile(new DefaultStateBackend(), () => ConformanceDocument(false, false), false, false, false, false),
    };
    var expectedCapabilities = new[] { 24, 24, 24, 24, 24, 23, 24 };
    var expectedInput = new[] { 16, 0, 16, 1, 2, 0, 0 };
    var expectedDiagnostics = new[] { 11, 11, 0, 0, 0, 0, 0 };
    var expectedRender = new[] { 17, 17, 0, 0, 0, 0, 0 };
    var expectedRenderAccepted = new[] { 17, 1, 0, 0, 0, 0, 0 };
    var expectedRenderRejected = new[] { 0, 16, 0, 0, 0, 0, 0 };
    for (var i = 0; i < profiles.Length; i++)
    {
        var report = BackendConformance.Run(profiles[i], directory);
        if (i < 2 && report.ResourceCases != 2) throw new InvalidOperationException("Resource lifecycle fixture is not reported.");
        if (report.CapabilityCases != expectedCapabilities[i] || report.AdditionalCapabilityCases != (i == 5 ? 2 : 0) || report.InputCases != expectedInput[i] || report.DiagnosticCases != expectedDiagnostics[i] || report.RenderCases != expectedRender[i] || report.RenderAccepted != expectedRenderAccepted[i] || report.RenderRejected != expectedRenderRejected[i] || report.Skipped.Count == 0) throw new InvalidOperationException("Generic conformance coverage differs.");
        if (!System.Linq.Enumerable.Contains(report.Skipped, "capability:missing-base-render: needs configurable missing renderer")) throw new InvalidOperationException("Required scope omissions were not reported.");
        if (i < 2 && System.Linq.Enumerable.Any(report.Skipped, value => value.StartsWith("diagnostics:font-", StringComparison.Ordinal))) throw new InvalidOperationException("Public text fixture was skipped.");
        if (i < 2 && System.Linq.Enumerable.Any(report.Skipped, value => value.StartsWith("diagnostics:resource-", StringComparison.Ordinal))) throw new InvalidOperationException("Public resource fixture was skipped.");
        if (i == 5 && !System.Linq.Enumerable.Contains(report.Skipped, "capability:unknown-extension: fixture name is declared supported")) throw new InvalidOperationException("Declared extension collision was not reported.");
        Console.WriteLine($"Profile {i}: capability={report.CapabilityCases} additional={report.AdditionalCapabilityCases} input={report.InputCases} diagnostics={report.DiagnosticCases} render-accepted={report.RenderAccepted} render-rejected={report.RenderRejected} resource={report.ResourceCases} skipped={report.Skipped.Count}");
        foreach (var skip in report.Skipped) Console.WriteLine("  skipped " + skip);
    }
    // GH-46 AC-11: profile validation and fixture values must drive checks before host calls.
    var hardeningFailures = new System.Collections.Generic.List<string>();
    {
        var probe = new CountingBackend();
        var shared = ConformanceDocument(false, false);
        try { BackendConformance.Run(new BackendProfile(probe, () => shared, false, false, false, false), directory); hardeningFailures.Add("shared document accepted"); }
        catch (ArgumentException) { }
        catch (Exception error) { hardeningFailures.Add("shared document wrong error: " + error.Message); }
        if (probe.Calls != 0) hardeningFailures.Add("shared document reached backend");
    }
    {
        var probe = new CountingBackend();
        var shared = ConformanceDocument(false, false);
        Document Factory() { var value = ConformanceDocument(false, false); value.root.layout = shared.root.layout; return value; }
        try { BackendConformance.Run(new BackendProfile(probe, Factory, false, false, false, false), directory); hardeningFailures.Add("shared layout accepted"); }
        catch (ArgumentException) { }
        catch (Exception error) { hardeningFailures.Add("shared layout wrong error: " + error.Message); }
        if (probe.Calls != 0) hardeningFailures.Add("shared layout reached backend");
    }
    {
        var probe = new CountingBackend();
        try { BackendConformance.Run(new BackendProfile(probe, () => ConformanceDocument(false, false), false, false, false, true, _ => "style.background"), directory); hardeningFailures.Add("render policy accepted"); }
        catch (ArgumentException) { }
        catch (Exception error) { hardeningFailures.Add("render policy wrong error: " + error.Message); }
        if (probe.Calls != 0) hardeningFailures.Add("render policy reached backend");
    }
    {
        var probe = new CountingBackend { Throw = true };
        try { BackendConformance.Run(new BackendProfile(probe, () => ConformanceDocument(false, false), false, false, false, false), directory); hardeningFailures.Add("backend exception absent"); }
        catch (InvalidOperationException error) { if (!Equals(error.Data["case"], "capability:empty") || error.Message != "host failure") hardeningFailures.Add("backend exception case missing"); }
    }
    {
        var result = BackendConformance.Run(new BackendProfile(new ExternalBackend.Backend(), () => ConformanceDocument(false, false), false, false, true, false, CreateWithoutRenderer: () => new ExternalBackend.Backend(false)), directory);
        if (result.CapabilityCases != 25 || System.Linq.Enumerable.Contains(result.Skipped, "capability:missing-base-render: needs configurable missing renderer")) hardeningFailures.Add("missing renderer case not replayed");
    }
    var temporary = System.IO.Directory.CreateTempSubdirectory("morph-conformance-");
    var files = new[] { "backend-capabilities.json", "backend-input.json", "backend-diagnostics.json", "backend-render.json", "backend-text-width.json", "backend-resource-lifecycle.json" };
    try
    {
        foreach (var name in files) System.IO.File.Copy(System.IO.Path.Combine(directory, name), System.IO.Path.Combine(temporary.FullName, name));
        var inputPath = System.IO.Path.Combine(temporary.FullName, "backend-input.json");
        var inputJson = System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(inputPath)).AsArray();
        foreach (var item in inputJson) if ((string)item["id"] == "buffer-small") item["retry"]["events"][0]["event"] = "fixture-different";
        System.IO.File.WriteAllText(inputPath, inputJson.ToJsonString());
        var rejected = false;
        try { BackendConformance.Run(new BackendProfile(new ExternalBackend.InputBackend(), () => ConformanceDocument(true, false), true, true, false, false), temporary.FullName); }
        catch (InvalidOperationException error) when (error.Message.Contains("Input retry event differs: buffer-small") && Equals(error.Data["case"], "input:buffer-small")) { rejected = true; }
        if (!rejected) hardeningFailures.Add("retry expectation ignored");
        System.IO.File.Copy(System.IO.Path.Combine(directory, "backend-input.json"), inputPath, true);
        var diagnosticPath = System.IO.Path.Combine(temporary.FullName, "backend-diagnostics.json");
        var diagnosticJson = System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(diagnosticPath)).AsArray();
        foreach (var item in diagnosticJson) if ((string)item["operation"] == "create") { item["documentVersion"] = 98; item["observedCause"] = "98"; if ((string)item["sink"] != "throw") item["cause"] = "98"; }
        System.IO.File.WriteAllText(diagnosticPath, diagnosticJson.ToJsonString());
        try { BackendConformance.Run(new BackendProfile(new ExternalBackend.Backend(), () => ConformanceDocument(false, false), false, false, true, false), temporary.FullName); }
        catch (Exception error) { hardeningFailures.Add("fixture document version ignored: " + error.Message); }
    }
    finally
    {
        foreach (var name in files) { var path = System.IO.Path.Combine(temporary.FullName, name); if (System.IO.File.Exists(path)) System.IO.File.Delete(path); }
        temporary.Delete();
    }
    if (hardeningFailures.Count != 0) throw new InvalidOperationException("Conformance hardening probes: " + string.Join("; ", hardeningFailures));
    // A broken implementation and an inaccurate input declaration must not pass the suite.
    foreach (var test in new[] {
        (new BackendProfile(new BrokenBackend(), () => ConformanceDocument(false, false), false, false, false, false), "Capability success result differs: empty"),
        (new BackendProfile(new ResourceDefectBackend(ResourceDefect.DisposedRead), () => ConformanceDocument(false, false), false, false, true, false, Resource: true), "Disposed slot allowed current access"),
        (new BackendProfile(new ResourceDefectBackend(ResourceDefect.ReplacementLeak), () => ConformanceDocument(false, false), false, false, true, false, Resource: true), "Active resource replacement did not release previous lease"),
        (new BackendProfile(new ResourceDefectBackend(ResourceDefect.RetrySuccess), () => ConformanceDocument(false, false), false, false, true, false, Resource: true), "Retry resource success differs"),
        (new BackendProfile(new ResourceDefectBackend(ResourceDefect.RetryFailure), () => ConformanceDocument(false, false), false, false, true, false, Resource: true), "Retry resource failure differs"),
        (new BackendProfile(new ResourceDefectBackend(ResourceDefect.SwallowCancellation), () => ConformanceDocument(false, false), false, false, true, false, Resource: true), "Cancellation callback exception was swallowed"),
        (new BackendProfile(new ResourceDefectBackend(ResourceDefect.SwallowRelease), () => ConformanceDocument(false, false), false, false, true, false, Resource: true), "Resource release exception was swallowed"),
        (new BackendProfile(new ResourceDefectBackend(ResourceDefect.SinkAfterDispose), () => ConformanceDocument(false, false), false, false, true, false, Resource: true), "Resource sink called after disposal"),
        (new BackendProfile(new ResourceDefectBackend(ResourceDefect.Reentrant), () => ConformanceDocument(false, false), false, false, true, false, Resource: true), "Resource diagnostic reentry was accepted"),
        (new BackendProfile(new ResourceDefectBackend(ResourceDefect.LateLeak), () => ConformanceDocument(false, false), false, false, true, false, Resource: true), "Late resource release differs"),
        (new BackendProfile(new ResourceDefectBackend(ResourceDefect.ForeignTicket), () => ConformanceDocument(false, false), false, false, true, false, Resource: true), "Invalid resource ticket transferred ownership"),
        (new BackendProfile(new ResourceDefectBackend(ResourceDefect.WrongThread), () => ConformanceDocument(false, false), false, false, true, false, Resource: true), "Wrong-thread resource completion transferred ownership"),
        (new BackendProfile(new ResourceDefectBackend(ResourceDefect.SinklessRetry), () => ConformanceDocument(false, false), false, false, true, false, Resource: true), "Resource fallback differs: resource-without-sink"),
        (new BackendProfile(new ResourceDefectBackend(ResourceDefect.DuplicateRelease), () => ConformanceDocument(false, false), false, false, true, false, Resource: true), "Duplicate active lease was released"),
        (new BackendProfile(new TextDefectBackend(TextDefect.Policy), () => ConformanceDocument(false, false), false, false, true, false, Text: true), "Ready text behavior differs"),
        (new BackendProfile(new TextDefectBackend(TextDefect.FallbackPolicy), () => ConformanceDocument(false, false), false, false, true, false, Text: true), "Text measure and draw differ: font-observed"),
        (new BackendProfile(new TextDefectBackend(TextDefect.Forged), () => ConformanceDocument(false, false), false, false, true, false, Text: true), "Invalid text token was accepted"),
        (new BackendProfile(new TextDefectBackend(TextDefect.Foreign), () => ConformanceDocument(false, false), false, false, true, false, Text: true), "Cross-instance text token was accepted"),
        (new BackendProfile(new TextDefectBackend(TextDefect.Stale), () => ConformanceDocument(false, false), false, false, true, false, Text: true), "Stale text token was accepted"),
        (new BackendProfile(new TextDefectBackend(TextDefect.Sinkless), () => ConformanceDocument(false, false), false, false, true, false, Text: true), "Text fallback differs: font-without-sink"),
        (new BackendProfile(new TextDefectBackend(TextDefect.WrongDiagnostic), () => ConformanceDocument(false, false), false, false, true, false, Text: true), "Text pending diagnostic differs"),
        (new BackendProfile(new ExternalBackend.InputBackend(), () => ConformanceDocument(true, false), true, true, false, false, Text: true), "Declared text capability unavailable"),
        (new BackendProfile(new InMemoryBackend(), () => ConformanceDocument(true, true), false, false, true, true), "Input interface contradicts declared availability"),
        (new BackendProfile(new InMemoryBackend(), () => ConformanceDocument(true, true), true, true, false, true), "Diagnostic interface declaration does not match"),
        (new BackendProfile(new BadRenderBackend(), () => ConformanceDocument(false, false), false, false, false, false), "Root frame or document snapshot differs"),
        (new BackendProfile(new BadInputBackend(), () => ConformanceDocument(true, false), true, true, false, false), "Input event differs: ordered-two"),
        (new BackendProfile(new BadDiagnosticBackend(), () => ConformanceDocument(false, false), false, false, true, false), "Diagnostic fixture differs: observed"),
        (new BackendProfile(new BadReentrantBackend(), () => ConformanceDocument(false, false), false, false, true, false), "Diagnostic reentry or replacement differs"),
        (new BackendProfile(new BadReplacementBackend(), () => ConformanceDocument(false, false), false, false, false, true, item => item.GetProperty("expectedField").GetString()), "Rejected render replacement changed state: opaque-rgb"),
        (new BackendProfile(new LifetimeDefectBackend(LifetimeDefect.Thread), () => ConformanceDocument(false, false), false, false, false, false), "Instance accepted a call from another thread"),
        (new BackendProfile(new LifetimeDefectBackend(LifetimeDefect.Disposal), () => ConformanceDocument(false, false), false, false, false, false), "Disposed instance accepted a call"),
        (new BackendProfile(new LifetimeDefectBackend(LifetimeDefect.Snapshot), () => ConformanceDocument(false, false), false, false, false, false), "Root frame or document snapshot differs"),
        (new BackendProfile(new LifetimeDefectBackend(LifetimeDefect.ValidReplacement), () => ConformanceDocument(false, false), false, false, false, false), "Valid replacement failed"),
        (new BackendProfile(new BadInputDiagnosticBackend(), () => ConformanceDocument(true, true), true, true, true, false), "Input diagnostic sink differs"),
    })
    {
        var rejected = false;
        try { BackendConformance.Run(test.Item1, directory); }
        catch (InvalidOperationException error) when (error.Message.Contains(test.Item2)) { rejected = true; }
        if (!rejected) throw new InvalidOperationException("Generic conformance failed to detect the intended defect: " + test.Item2);
    }
    // GH-46 AC-5: successful replacement must not be reported as disposal.
    var disposedReplacementRejected = false;
    try { BackendConformance.Run(new BackendProfile(new TextDefectBackend(TextDefect.DisposedAfterReplace), () => ConformanceDocument(false, false), false, false, true, false, Text: true), directory); }
    catch (ObjectDisposedException) { disposedReplacementRejected = true; }
    if (!disposedReplacementRejected) throw new InvalidOperationException("Disposed replacement was accepted.");
    // GH-46 AC-6: one cancellation callback failure can propagate without an aggregate.
    try { BackendConformance.Run(new BackendProfile(new ResourceDefectBackend(ResourceDefect.UnwrapCancellation), () => ConformanceDocument(false, false), false, false, true, false, Resource: true), directory); }
    catch (Exception error) { throw new InvalidOperationException("Single cancellation exception rejected: " + error.Message, error); }
    // GH-46 AC-6: equivalent facades for a slot need not be the same object.
    try
    {
        var facadeReport = BackendConformance.Run(new BackendProfile(new ResourceFacadeBackend(), () => ConformanceDocument(false, false), false, false, false, false, Resource: true), directory);
        if (!System.Linq.Enumerable.Contains(facadeReport.Skipped, "diagnostics:resource-observed: diagnostic sink not declared")) throw new InvalidOperationException("Resource diagnostic omission reason differs.");
    }
    catch (Exception error) { throw new InvalidOperationException("Equivalent resource facades rejected: " + error.Message, error); }
    // Review probes: valid multi-version and negotiated-only implementations must pass.
    var reviewFailures = new System.Collections.Generic.List<string>();
    try
    {
        var versions = new[] { new BackendCapability("ext.example.sparkle", 1), new BackendCapability("ext.example.sparkle", 2) };
        var report = BackendConformance.Run(new BackendProfile(new ExtendedBackend(true), () => ConformanceDocument(false, false), false, false, false, false, AdditionalCapabilities: versions), directory);
        if (report.AdditionalCapabilityCases != 3) reviewFailures.Add("multi-version count");
    }
    catch (Exception error) { reviewFailures.Add("multi-version: " + error.Message); }
    try { BackendConformance.Run(new BackendProfile(new NegotiatedInputBackend(), () => ConformanceDocument(true, false), true, true, false, false), directory); }
    catch (Exception error) { reviewFailures.Add("negotiated-only: " + error.Message); }
    try
    {
        BackendConformance.Run(new BackendProfile(new BrokenBackend(), () => ConformanceDocument(false, false), false, false, false, false, AdditionalCapabilities: new[] { new BackendCapability("morph.future", 1) }), directory);
        reviewFailures.Add("standard namespace accepted");
    }
    catch (ArgumentException) { }
    catch (Exception error) { reviewFailures.Add("standard namespace wrong failure: " + error.Message); }
    try
    {
        BackendConformance.Run(new BackendProfile(new ExternalBackend.Backend(), () => ConformanceDocument(false, false), false, false, true, true, _ => "style.background"), directory);
        reviewFailures.Add("absent render field accepted");
    }
    catch (ArgumentException) { }
    catch (Exception error) { reviewFailures.Add("render policy wrong failure: " + error.Message); }
    try { BackendConformance.Run(new BackendProfile(new ResetStateBackend(), () => ConformanceDocument(false, false), false, false, true, false), directory); }
    catch (Exception error) { reviewFailures.Add("valid state reset: " + error.Message); }
    var blocked = new BlockingThreadBackend();
    try
    {
        BackendConformance.Run(new BackendProfile(blocked, () => ConformanceDocument(false, false), false, false, false, false, WrongThreadTimeout: TimeSpan.FromMilliseconds(100)), directory);
        reviewFailures.Add("blocked thread accepted");
    }
    catch (InvalidOperationException error)
    {
        if (!Equals(error.Data["code"], "thread-timeout") || !Equals(error.Data["case"], "lifecycle:wrong-thread")) reviewFailures.Add("thread timeout unstructured: " + error.Message);
    }
    finally
    {
        if (blocked.ConcurrentDispose) reviewFailures.Add("disposed while wrong-thread call active");
        blocked.Release.Set();
        if (!blocked.Exited.Wait(TimeSpan.FromSeconds(10))) reviewFailures.Add("blocked thread did not exit");
    }
    if (reviewFailures.Count != 0) throw new InvalidOperationException("Conformance review probes: " + string.Join("; ", reviewFailures));
    Console.WriteLine("Generic conformance: memory, external render and external input passed.");
}

static Document ConformanceDocument(bool input, bool memory)
{
    var children = FSharpList<Node>.Empty;
    if (input)
    {
        var button = new Node { id = "button", kind = "button", text = memory ? "" : null, layout = new Layout { x = 0, y = 0, width = 50, height = 30 }, events = new Events { click = "activate" }, children = FSharpList<Node>.Empty };
        children = ListModule.OfSeq(new[] { button });
    }
    return new Document { version = 1, name = "conformance", viewport = new Viewport { width = 100, height = 80 }, root = new Node { id = "root", kind = "panel", layout = new Layout { x = 0, y = 0, width = 100, height = 80 }, children = children } };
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
    public readonly System.Collections.Generic.List<string> Causes = new System.Collections.Generic.List<string>();
    public Action OnEmit;
    public DiagnosticObserver(bool shouldThrow) { this.shouldThrow = shouldThrow; }
    public void Emit(BackendDiagnostic diagnostic) { Count++; Last = diagnostic; Codes.Add(diagnostic.Code); Severities.Add(diagnostic.Severity); Causes.Add(diagnostic.Cause); OnEmit?.Invoke(); if (shouldThrow) throw new InvalidOperationException("sink failed"); }
}

sealed class BrokenBackend : IBackend
{
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        instance = null; diagnostic = null; return true;
    }
}

sealed class ExtendedBackend : IBackend
{
    private readonly IBackend inner = new ExternalBackend.Backend();
    private readonly bool multi;
    public ExtendedBackend(bool multi = false) { this.multi = multi; }
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        if (required == null) return inner.TryCreate(document, null, out instance, out diagnostic);
        var filtered = new System.Collections.Generic.List<BackendCapability>();
        foreach (var capability in required)
        {
            if (capability.Name == "ext.example.sparkle" && capability.Version > 0 && capability.Version != 1 && !(multi && capability.Version == 2))
            {
                instance = null;
                diagnostic = new BackendDiagnostic("unsupported-capability-version", "error", null, "capability", capability.Name + "@" + capability.Version.ToString(System.Globalization.CultureInfo.InvariantCulture));
                return false;
            }
            if (capability.Name != "ext.example.sparkle" || (capability.Version != 1 && !(multi && capability.Version == 2))) filtered.Add(capability);
        }
        return inner.TryCreate(document, filtered.ToArray(), out instance, out diagnostic);
    }
}

sealed class BadRenderBackend : IBackend
{
    private readonly IBackend inner = new ExternalBackend.Backend();
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        var ok = inner.TryCreate(document, required, out var candidate, out diagnostic);
        instance = candidate == null ? null : new BadRenderInstance(candidate);
        return ok;
    }
    private sealed class BadRenderInstance : IBackendInstance
    {
        private readonly IBackendInstance inner;
        public BadRenderInstance(IBackendInstance value) { inner = value; }
        public void SetState(string key, string value) => inner.SetState(key, value);
        public string GetState(string key) => inner.GetState(key);
        public bool TryReplace(Document value, out BackendDiagnostic error) => inner.TryReplace(value, out error);
        public void SubmitFrame(IBackendRenderSink sink) => sink.Submit(ReadOnlySpan<BackendRenderCommand>.Empty);
        public void Dispose() => inner.Dispose();
    }
}
sealed class BadInputBackend : IBackend
{
    private readonly IBackend inner = new ExternalBackend.InputBackend();
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        var ok = inner.TryCreate(document, required, out var candidate, out diagnostic);
        instance = candidate == null ? null : new BadInputInstance(candidate);
        return ok;
    }
    private sealed class BadInputInstance : IBackendInstance, IBackendInput
    {
        private readonly IBackendInstance inner;
        private readonly IBackendInput input;
        public BadInputInstance(IBackendInstance value) { inner = value; input = (IBackendInput)value; }
        public void SetState(string key, string value) => inner.SetState(key, value);
        public string GetState(string key) => inner.GetState(key);
        public bool TryReplace(Document value, out BackendDiagnostic error) => inner.TryReplace(value, out error);
        public void SubmitFrame(IBackendRenderSink sink) => inner.SubmitFrame(sink);
        public void Dispose() => inner.Dispose();
        public bool Supports(BackendCapability value) => input.Supports(value);
        public bool SupportsKey(string value) => input.SupportsKey(value);
        public string FocusedId => input.FocusedId;
        public bool TryDispatch(ReadOnlySpan<BackendInput> actions, Span<BackendEvent> events, out int count, out BackendDiagnostic error)
        {
            var ok = input.TryDispatch(actions, events, out count, out error);
            if (ok && count > 0) events[0] = new BackendEvent("wrong", "wrong");
            return ok;
        }
    }
}
sealed class BadDiagnosticBackend : IBackendWithDiagnostics
{
    private readonly IBackendWithDiagnostics inner = new ExternalBackend.Backend();
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic) => inner.TryCreate(document, required, out instance, out diagnostic);
    public bool TryCreateWithDiagnostics(Document document, BackendCapability[] required, IBackendDiagnosticSink sink, out IBackendInstance instance, out BackendDiagnostic diagnostic) => inner.TryCreateWithDiagnostics(document, required, null, out instance, out diagnostic);
}

sealed class BadReplacementBackend : IBackend
{
    private readonly IBackend inner = new ExternalBackend.Backend();
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        var ok = inner.TryCreate(document, required, out var candidate, out diagnostic);
        instance = candidate == null ? null : new BadReplacementInstance(candidate);
        return ok;
    }
    private sealed class BadReplacementInstance : IBackendInstance
    {
        private readonly IBackendInstance inner;
        public BadReplacementInstance(IBackendInstance value) { inner = value; }
        public void SetState(string key, string value) => inner.SetState(key, value);
        public string GetState(string key) => inner.GetState(key);
        public void SubmitFrame(IBackendRenderSink sink) => inner.SubmitFrame(sink);
        public bool TryReplace(Document value, out BackendDiagnostic error)
        {
            var ok = inner.TryReplace(value, out error);
            if (!ok && value != null) inner.SetState("conformance", "changed");
            return ok;
        }
        public void Dispose() => inner.Dispose();
    }
}

sealed class BadReentrantBackend : IBackendWithDiagnostics
{
    private readonly IBackendWithDiagnostics inner = new ExternalBackend.Backend();
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic) => inner.TryCreate(document, required, out instance, out diagnostic);
    public bool TryCreateWithDiagnostics(Document document, BackendCapability[] required, IBackendDiagnosticSink sink, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        var relay = sink == null ? null : new Relay(sink);
        var ok = inner.TryCreateWithDiagnostics(document, required, relay, out var candidate, out diagnostic);
        var wrapper = candidate == null ? null : new Instance(candidate);
        if (relay != null) relay.Owner = wrapper;
        instance = wrapper;
        return ok;
    }
    private sealed class Relay : IBackendDiagnosticSink
    {
        private readonly IBackendDiagnosticSink sink;
        public Instance Owner;
        public Relay(IBackendDiagnosticSink value) { sink = value; }
        public void Emit(BackendDiagnostic diagnostic)
        {
            if (Owner != null) Owner.Reporting = true;
            try { sink.Emit(diagnostic); }
            finally { if (Owner != null) Owner.Reporting = false; }
        }
    }
    private sealed class Instance : IBackendInstance
    {
        private readonly IBackendInstance inner;
        public bool Reporting;
        public Instance(IBackendInstance value) { inner = value; }
        public void SetState(string key, string value) { if (!Reporting) inner.SetState(key, value); }
        public string GetState(string key) => inner.GetState(key);
        public bool TryReplace(Document value, out BackendDiagnostic error) => inner.TryReplace(value, out error);
        public void SubmitFrame(IBackendRenderSink sink) => inner.SubmitFrame(sink);
        public void Dispose() => inner.Dispose();
    }
}

// The public contract does not prescribe a value for an unset state key.
sealed class DefaultStateBackend : IBackend
{
    private readonly IBackend inner = new ExternalBackend.Backend();
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        var ok = inner.TryCreate(document, required, out var candidate, out diagnostic);
        instance = candidate == null ? null : new Instance(candidate);
        return ok;
    }
    private sealed class Instance : IBackendInstance
    {
        private readonly IBackendInstance inner;
        public Instance(IBackendInstance value) { inner = value; }
        public void SetState(string key, string value) => inner.SetState(key, value);
        public string GetState(string key) => inner.GetState(key) ?? "unset";
        public bool TryReplace(Document value, out BackendDiagnostic error) => inner.TryReplace(value, out error);
        public void SubmitFrame(IBackendRenderSink sink) => inner.SubmitFrame(sink);
        public void Dispose() => inner.Dispose();
    }
}

sealed class NegotiatedInputBackend : IBackend
{
    private readonly IBackend inner = new ExternalBackend.InputBackend();
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        var ok = inner.TryCreate(document, required, out var candidate, out diagnostic);
        var requested = false;
        if (required != null) foreach (var item in required) if (item.Name == BackendCapabilities.Pointer.Name || item.Name == BackendCapabilities.KeyboardActivate.Name) requested = true;
        instance = candidate == null || requested ? candidate : new Hidden(candidate);
        return ok;
    }
    private sealed class Hidden : IBackendInstance
    {
        private readonly IBackendInstance inner;
        public Hidden(IBackendInstance value) { inner = value; }
        public void SetState(string key, string value) => inner.SetState(key, value);
        public string GetState(string key) => inner.GetState(key);
        public bool TryReplace(Document value, out BackendDiagnostic error) => inner.TryReplace(value, out error);
        public void SubmitFrame(IBackendRenderSink sink) => inner.SubmitFrame(sink);
        public void Dispose() => inner.Dispose();
    }
}
sealed class BlockingThreadBackend : IBackend
{
    private readonly IBackend inner = new ExternalBackend.Backend();
    public readonly System.Threading.ManualResetEventSlim Release = new(false);
    public readonly System.Threading.ManualResetEventSlim Exited = new(false);
    public bool ConcurrentDispose;
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        var ok = inner.TryCreate(document, required, out var candidate, out diagnostic);
        instance = candidate == null ? null : new Instance(candidate, this);
        return ok;
    }
    private sealed class Instance : IBackendInstance
    {
        private readonly IBackendInstance inner;
        private readonly int owner = Environment.CurrentManagedThreadId;
        private readonly BlockingThreadBackend backend;
        private int active;
        public Instance(IBackendInstance value, BlockingThreadBackend backend) { inner = value; this.backend = backend; }
        public void SetState(string key, string value) => inner.SetState(key, value);
        public string GetState(string key)
        {
            if (Environment.CurrentManagedThreadId == owner) return inner.GetState(key);
            System.Threading.Interlocked.Increment(ref active);
            try { backend.Release.Wait(); return inner.GetState(key); }
            finally { System.Threading.Interlocked.Decrement(ref active); backend.Exited.Set(); }
        }
        public bool TryReplace(Document value, out BackendDiagnostic error) => inner.TryReplace(value, out error);
        public void SubmitFrame(IBackendRenderSink sink) => inner.SubmitFrame(sink);
        public void Dispose() { if (System.Threading.Volatile.Read(ref active) != 0) backend.ConcurrentDispose = true; inner.Dispose(); }
    }
}

enum LifetimeDefect { Thread, Disposal, Snapshot, ValidReplacement }
sealed class LifetimeDefectBackend : IBackend
{
    private readonly IBackend inner = new ExternalBackend.Backend();
    private readonly LifetimeDefect defect;
    public LifetimeDefectBackend(LifetimeDefect value) { defect = value; }
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        var ok = inner.TryCreate(document, required, out var candidate, out diagnostic);
        instance = candidate == null ? null : new Instance(candidate, document, defect);
        return ok;
    }
    private sealed class Instance : IBackendInstance
    {
        private readonly IBackendInstance inner;
        private readonly Document document;
        private readonly LifetimeDefect defect;
        private readonly int owner = Environment.CurrentManagedThreadId;
        public Instance(IBackendInstance value, Document source, LifetimeDefect kind) { inner = value; document = source; defect = kind; }
        public void SetState(string key, string value) => inner.SetState(key, value);
        public string GetState(string key) => defect == LifetimeDefect.Thread && Environment.CurrentManagedThreadId != owner ? "wrong-thread" : inner.GetState(key);
        public bool TryReplace(Document value, out BackendDiagnostic error)
        {
            if (value != null && defect == LifetimeDefect.ValidReplacement) { error = new BackendDiagnostic("invalid-document", "error", null, "document", "wrong"); return false; }
            return inner.TryReplace(value, out error);
        }
        public void SubmitFrame(IBackendRenderSink sink)
        {
            if (defect != LifetimeDefect.Snapshot) { inner.SubmitFrame(sink); return; }
            var layout = document.root.layout;
            var frame = new[] { BackendRenderCommand.Create(document.root.id, "panel", BackendRect.Create(layout.x, layout.y, layout.width, layout.height), BackendRect.Create(0, 0, document.viewport.width, document.viewport.height), true, null, default, default) };
            sink.Submit(frame);
        }
        public void Dispose() { if (defect != LifetimeDefect.Disposal) inner.Dispose(); }
    }
}
sealed class BadInputDiagnosticBackend : IBackendWithDiagnostics
{
    private readonly IBackendWithDiagnostics inner = new InMemoryBackend();
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic) => inner.TryCreate(document, required, out instance, out diagnostic);
    public bool TryCreateWithDiagnostics(Document document, BackendCapability[] required, IBackendDiagnosticSink sink, out IBackendInstance instance, out BackendDiagnostic diagnostic)
        => inner.TryCreateWithDiagnostics(document, required, sink == null ? null : new Relay(sink), out instance, out diagnostic);
    private sealed class Relay : IBackendDiagnosticSink
    {
        private readonly IBackendDiagnosticSink sink;
        public Relay(IBackendDiagnosticSink value) { sink = value; }
        public void Emit(BackendDiagnostic diagnostic)
        {
            if (diagnostic.Field != "pointer" && diagnostic.Field != "key" && diagnostic.Field != "events") sink.Emit(diagnostic);
        }
    }
}

// GH-46 AC-11: successful replacement may reset state.
sealed class ResetStateBackend : IBackendWithDiagnostics
{
    private readonly IBackendWithDiagnostics inner = new ExternalBackend.Backend();
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        var ok = inner.TryCreate(document, required, out var result, out diagnostic);
        instance = result == null ? null : new Instance(result);
        return ok;
    }
    public bool TryCreateWithDiagnostics(Document document, BackendCapability[] required, IBackendDiagnosticSink sink, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        var ok = inner.TryCreateWithDiagnostics(document, required, sink, out var result, out diagnostic);
        instance = result == null ? null : new Instance(result);
        return ok;
    }
    private sealed class Instance : IBackendInstance
    {
        private readonly IBackendInstance inner;
        private bool reset;
        public Instance(IBackendInstance value) { inner = value; }
        public void SetState(string key, string value) { inner.SetState(key, value); reset = false; }
        public string GetState(string key) { var value = inner.GetState(key); return reset ? null : value; }
        public bool TryReplace(Document document, out BackendDiagnostic diagnostic) { var ok = inner.TryReplace(document, out diagnostic); if (ok) reset = true; return ok; }
        public void SubmitFrame(IBackendRenderSink sink) => inner.SubmitFrame(sink);
        public void Dispose() => inner.Dispose();
    }
}

sealed class NullCauseTextHost : IBackendTextHost
{
    public int Measured;
    public BackendFontStatus FontStatus(string id, out string cause) { cause = null; return id == "primary" ? BackendFontStatus.Failed : BackendFontStatus.Ready; }
    public BackendTextSize Measure(BackendTextPolicy policy, string text) { Measured++; return new BackendTextSize(text.Length, 1); }
    public void Draw(BackendTextPolicy policy, string text, BackendTextSize size) { }
}

// GH-46 AC-5, AC-11: independent mutants prove common text checks detect defects.
enum TextDefect { Policy, FallbackPolicy, Forged, Foreign, Stale, DisposedAfterReplace, Sinkless, WrongDiagnostic }
sealed class TextDefectBackend : IBackendWithDiagnostics
{
    private readonly IBackendWithDiagnostics inner = new ExternalBackend.Backend();
    private readonly TextDefect defect;
    private readonly System.Collections.Generic.HashSet<IBackendPreparedText> issued = new(System.Collections.Generic.ReferenceEqualityComparer.Instance);
    public TextDefectBackend(TextDefect defect) { this.defect = defect; }
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        var ok = inner.TryCreate(document, required, out var candidate, out diagnostic);
        instance = candidate == null ? null : new Wrapped(candidate, defect, issued);
        return ok;
    }
    public bool TryCreateWithDiagnostics(Document document, BackendCapability[] required, IBackendDiagnosticSink sink, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        var ok = inner.TryCreateWithDiagnostics(document, required, sink, out var candidate, out diagnostic);
        instance = candidate == null ? null : new Wrapped(candidate, defect, issued);
        return ok;
    }
    private sealed class Wrapped : IBackendInstance, IBackendText
    {
        private readonly IBackendInstance inner;
        private readonly TextDefect defect;
        private bool textCreated;
        private readonly System.Collections.Generic.HashSet<IBackendPreparedText> issued;
        public Wrapped(IBackendInstance inner, TextDefect defect, System.Collections.Generic.HashSet<IBackendPreparedText> issued) { this.inner = inner; this.defect = defect; this.issued = issued; }
        public void SetState(string key, string value) => inner.SetState(key, value);
        public string GetState(string key) => inner.GetState(key);
        public void SubmitFrame(IBackendRenderSink sink) => inner.SubmitFrame(sink);
        public bool TryReplace(Document document, out BackendDiagnostic diagnostic) { var ok = inner.TryReplace(document, out diagnostic); if (ok && textCreated && defect == TextDefect.DisposedAfterReplace) inner.Dispose(); return ok; }
        public void Dispose() => inner.Dispose();
        public IBackendTextSession CreateTextSession(IBackendTextHost host, BackendTextPolicy policy, string fallback)
        {
            textCreated = true;
            var actual = defect == TextDefect.Policy || (defect == TextDefect.FallbackPolicy && fallback != null) ? BackendTextPolicy.Create(policy.FontId, 1, 0) : policy;
            return new Session(((IBackendText)inner).CreateTextSession(host, actual, fallback), host, actual, defect, issued);
        }
    }
    private sealed class Session : IBackendTextSession
    {
        private readonly IBackendTextSession inner;
        private readonly IBackendTextHost host;
        private readonly BackendTextPolicy policy;
        private readonly TextDefect defect;
        private readonly System.Collections.Generic.HashSet<IBackendPreparedText> issued;
        private readonly System.Collections.Generic.HashSet<IBackendPreparedText> own = new(System.Collections.Generic.ReferenceEqualityComparer.Instance);
        public Session(IBackendTextSession inner, IBackendTextHost host, BackendTextPolicy policy, TextDefect defect, System.Collections.Generic.HashSet<IBackendPreparedText> issued) { this.inner = inner; this.host = host; this.policy = policy; this.defect = defect; this.issued = issued; }
        public bool TryPrepare(string text, out IBackendPreparedText prepared, out BackendDiagnostic diagnostic)
        {
            var ok = inner.TryPrepare(text, out prepared, out diagnostic);
            if (ok) { issued.Add(prepared); own.Add(prepared); }
            if (!ok && defect == TextDefect.Sinkless && diagnostic.Code == "diagnostic-required") { host.Measure(policy, text); prepared = new BogusTextToken(); diagnostic = null; return true; }
            if (!ok && defect == TextDefect.WrongDiagnostic && diagnostic.Code == "font-pending") diagnostic = new BackendDiagnostic("font-failed", "error", null, "font", "wrong");
            return ok;
        }
        public bool TryDraw(IBackendPreparedText prepared, out BackendDiagnostic diagnostic)
        {
            try { return inner.TryDraw(prepared, out diagnostic); }
            catch (ArgumentException) when (defect == TextDefect.Forged) { diagnostic = null; return true; }
            catch (ArgumentException) when (defect == TextDefect.Foreign && prepared != null && issued.Contains(prepared) && !own.Contains(prepared)) { diagnostic = null; return true; }
            catch (InvalidOperationException error) when (defect == TextDefect.Stale && error is not ObjectDisposedException) { diagnostic = null; return true; }
        }
    }
}
sealed class BogusTextToken : IBackendPreparedText { }

// GH-46 AC-6, AC-11: intentionally broken adapters exercise resource conformance.
enum ResourceDefect { DisposedRead, SinkAfterDispose, Reentrant, LateLeak, ForeignTicket, WrongThread, SinklessRetry, DuplicateRelease, ReplacementLeak, RetrySuccess, RetryFailure, SwallowCancellation, SwallowRelease, UnwrapCancellation }
sealed class ResourceDefectBackend : IBackendWithDiagnostics
{
    private readonly IBackendWithDiagnostics inner = new ExternalBackend.Backend();
    private readonly ResourceDefect defect;
    public ResourceDefectBackend(ResourceDefect defect) { this.defect = defect; }
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        var ok = inner.TryCreate(document, required, out var candidate, out diagnostic);
        instance = candidate == null ? null : new Wrapped(candidate, defect, null);
        return ok;
    }
    public bool TryCreateWithDiagnostics(Document document, BackendCapability[] required, IBackendDiagnosticSink sink, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        var ok = inner.TryCreateWithDiagnostics(document, required, sink, out var candidate, out diagnostic);
        instance = candidate == null ? null : new Wrapped(candidate, defect, sink);
        return ok;
    }
    private sealed class Wrapped : IBackendInstance, IBackendResources
    {
        private readonly IBackendInstance inner;
        private readonly ResourceDefect defect;
        private readonly int ownerThread = Environment.CurrentManagedThreadId;
        private readonly IBackendDiagnosticSink sink;
        private bool disposed;
        private readonly System.Collections.Generic.Dictionary<string, IBackendResourceSlot> slots = new();
        public Wrapped(IBackendInstance inner, ResourceDefect defect, IBackendDiagnosticSink sink) { this.inner = inner; this.defect = defect; this.sink = sink; }
        public bool Disposed => disposed;
        public IBackendDiagnosticSink Sink => sink;
        public void SetState(string key, string value) => inner.SetState(key, value);
        public string GetState(string key)
        {
            try { return inner.GetState(key); }
            catch (InvalidOperationException error) when (defect == ResourceDefect.Reentrant && error is not ObjectDisposedException && Environment.CurrentManagedThreadId == ownerThread) { return "incorrectly-accepted"; }
        }
        public void SubmitFrame(IBackendRenderSink sink) => inner.SubmitFrame(sink);
        public bool TryReplace(Document document, out BackendDiagnostic diagnostic) => inner.TryReplace(document, out diagnostic);
        public void Dispose() { disposed = true; inner.Dispose(); }
        public IBackendResourceSlot ResourcesFor(string id)
        {
            if (!slots.TryGetValue(id, out var slot)) { slot = new Slot(((IBackendResources)inner).ResourcesFor(id), defect, this); slots.Add(id, slot); }
            return slot;
        }
    }
    private sealed class Slot : IBackendResourceSlot
    {
        private readonly IBackendResourceSlot inner;
        private readonly ResourceDefect defect;
        private readonly Wrapped parent;
        private readonly int owner = Environment.CurrentManagedThreadId;
        private IDisposable overrideCurrent;
        private string overrideId;
        private readonly System.Collections.Generic.HashSet<IBackendResourceTicket> retries = new(System.Collections.Generic.ReferenceEqualityComparer.Instance);
        private readonly System.Collections.Generic.HashSet<IBackendResourceTicket> issued = new(System.Collections.Generic.ReferenceEqualityComparer.Instance);
        public Slot(IBackendResourceSlot inner, ResourceDefect defect, Wrapped parent) { this.inner = inner; this.defect = defect; this.parent = parent; }
        public IDisposable Current { get { if (overrideCurrent != null) return overrideCurrent; try { return inner.Current; } catch (ObjectDisposedException) when (defect == ResourceDefect.DisposedRead) { return null; } } }
        public string CurrentId => overrideCurrent == null ? inner.CurrentId : overrideId;
        public IBackendResourceTicket Begin(string id, string fallbackId)
        {
            IBackendResourceTicket ticket;
            try { ticket = inner.Begin(id, fallbackId); }
            catch (AggregateException) when (defect == ResourceDefect.SwallowCancellation) { ticket = inner.Begin(id, fallbackId); }
            catch (AggregateException error) when (defect == ResourceDefect.UnwrapCancellation && error.Flatten().InnerExceptions.Count == 1)
            { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.Flatten().InnerExceptions[0]).Throw(); throw; }
            issued.Add(ticket); return ticket;
        }
        public BackendResourceCompletion Cancel() => inner.Cancel();
        public BackendResourceCompletion CompleteSuccess(IBackendResourceTicket ticket, IDisposable lease)
        {
            if (defect == ResourceDefect.ReplacementLeak && ticket != null && inner.Current != null && !ReferenceEquals(inner.Current, lease) && !ticket.Cancellation.IsCancellationRequested) { overrideCurrent = lease; overrideId = ticket.Id; return BackendResourceCompletion.Applied(); }
            if (defect == ResourceDefect.RetrySuccess && ticket != null && retries.Contains(ticket)) return BackendResourceCompletion.Ignored();
            if (defect == ResourceDefect.ForeignTicket && (ticket == null || !issued.Contains(ticket))) return BackendResourceCompletion.Ignored();
            if (defect == ResourceDefect.WrongThread && Environment.CurrentManagedThreadId != owner) return BackendResourceCompletion.Applied();
            if (defect == ResourceDefect.LateLeak && ticket != null && ticket.Cancellation.IsCancellationRequested) return BackendResourceCompletion.Ignored();
            BackendResourceCompletion result;
            try { result = inner.CompleteSuccess(ticket, lease); }
            catch (InvalidOperationException error) when (defect == ResourceDefect.SwallowRelease && error.Message.Contains("lease callback failed")) { return BackendResourceCompletion.Applied(); }
            if (defect == ResourceDefect.DuplicateRelease && result.Outcome == BackendResourceOutcome.Ignored && !ticket.Cancellation.IsCancellationRequested) lease.Dispose();
            return result;
        }
        public BackendResourceCompletion CompleteFailure(IBackendResourceTicket ticket, string cause)
        {
            if (defect == ResourceDefect.SinkAfterDispose && parent.Disposed && parent.Sink != null) parent.Sink.Emit(new BackendDiagnostic("resource-fallback", "warning", null, "resource", "wrong"));
            if (defect == ResourceDefect.RetryFailure && ticket != null && retries.Contains(ticket)) return BackendResourceCompletion.Ignored();
            var result = inner.CompleteFailure(ticket, cause);
            if (result.Outcome == BackendResourceOutcome.Retry) retries.Add(result.Ticket);
            return defect == ResourceDefect.SinklessRetry && result.Diagnostic?.Code == "diagnostic-required" ? BackendResourceCompletion.Retry(ticket) : result;
        }
        public BackendResourceCompletion CompleteCancelled(IBackendResourceTicket ticket) => inner.CompleteCancelled(ticket);
    }
}

sealed class ResourceFacadeBackend : IBackend
{
    private readonly IBackend inner = new ExternalBackend.Backend();
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        var ok = inner.TryCreate(document, required, out var candidate, out diagnostic);
        instance = candidate == null ? null : new Wrapped(candidate);
        return ok;
    }
    private sealed class Wrapped : IBackendInstance, IBackendResources
    {
        private readonly IBackendInstance inner;
        public Wrapped(IBackendInstance inner) { this.inner = inner; }
        public void SetState(string key, string value) => inner.SetState(key, value);
        public string GetState(string key) => inner.GetState(key);
        public void SubmitFrame(IBackendRenderSink sink) => inner.SubmitFrame(sink);
        public bool TryReplace(Document document, out BackendDiagnostic diagnostic) => inner.TryReplace(document, out diagnostic);
        public void Dispose() => inner.Dispose();
        public IBackendResourceSlot ResourcesFor(string id) => new Slot(((IBackendResources)inner).ResourcesFor(id));
    }
    private sealed class Slot : IBackendResourceSlot
    {
        private readonly IBackendResourceSlot inner;
        public Slot(IBackendResourceSlot inner) { this.inner = inner; }
        public IDisposable Current => inner.Current;
        public string CurrentId => inner.CurrentId;
        public IBackendResourceTicket Begin(string id, string fallbackId) => inner.Begin(id, fallbackId);
        public BackendResourceCompletion Cancel() => inner.Cancel();
        public BackendResourceCompletion CompleteSuccess(IBackendResourceTicket ticket, IDisposable lease) => inner.CompleteSuccess(ticket, lease);
        public BackendResourceCompletion CompleteFailure(IBackendResourceTicket ticket, string cause) => inner.CompleteFailure(ticket, cause);
        public BackendResourceCompletion CompleteCancelled(IBackendResourceTicket ticket) => inner.CompleteCancelled(ticket);
    }
}

sealed class CountingBackend : IBackend
{
    public int Calls;
    public bool Throw;
    public bool TryCreate(Document document, BackendCapability[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        Calls++; instance = null; diagnostic = null;
        if (Throw) throw new InvalidOperationException("host failure");
        return false;
    }
}
