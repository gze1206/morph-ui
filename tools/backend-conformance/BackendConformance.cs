using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.FSharp.Collections;
using Morph.Core;
using Morph.Core.Backend;

namespace Morph.Backend.Conformance;

// Test utility, not part of the stable runtime API. The document factory must return a fresh valid document.
public sealed record BackendProfile(IBackend Backend, Func<Document> CreateDocument, bool Pointer, bool Keyboard, bool Diagnostics, bool RenderFixtures, Func<JsonElement, string> UnsupportedRenderField = null, IReadOnlyList<BackendCapability> AdditionalCapabilities = null, TimeSpan? WrongThreadTimeout = null, bool Text = false, bool Resource = false, Func<IBackend> CreateWithoutRenderer = null);
public sealed record ConformanceReport(int CapabilityCases, int AdditionalCapabilityCases, int InputCases, int DiagnosticCases, int RenderAccepted, int RenderRejected, IReadOnlyList<string> Skipped, int ResourceCases)
{
    public int RenderCases => RenderAccepted + RenderRejected;
}

public static class BackendConformance
{
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static InvalidOperationException Failure(string code, string caseId, string message, Exception inner = null)
    {
        var error = new InvalidOperationException(message, inner);
        error.Data["code"] = code;
        error.Data["case"] = caseId;
        return error;
    }
    private static JsonDocument Fixture(string directory, string file) => JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, file)));
    private static string Id(JsonElement value) => value.GetProperty("id").GetString();
    private static double Coordinate(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) return value.GetDouble();
        return value.GetString() switch { "NaN" => double.NaN, "Infinity" => double.PositiveInfinity, _ => throw new InvalidDataException("Unknown input coordinate.") };
    }
    private static BackendCapability[] Requirements(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null) return null;
        var result = new List<BackendCapability>();
        foreach (var item in value.EnumerateArray()) result.Add(new BackendCapability(item.GetProperty("name").GetString(), item.GetProperty("version").GetInt32()));
        return result.ToArray();
    }
    private sealed class RenderSink : IBackendRenderSink
    {
        public BackendRenderCommand[] Commands = Array.Empty<BackendRenderCommand>();
        public void Submit(ReadOnlySpan<BackendRenderCommand> commands) => Commands = commands.ToArray();
    }
    private sealed class DiagnosticSink : IBackendDiagnosticSink
    {
        public readonly List<BackendDiagnostic> Seen = new();
        public bool Throw;
        public int ThrowAt;
        public Action Callback;
        public void Emit(BackendDiagnostic diagnostic) { Seen.Add(diagnostic); Callback?.Invoke(); if (Throw || (ThrowAt > 0 && Seen.Count == ThrowAt)) throw new InvalidOperationException("sink failed"); }
    }
    private sealed class TextHost : IBackendTextHost
    {
        private readonly string primary, cause, fallback;
        public int Measured, Drawn;
        public bool PrimaryReady;
        public BackendFontStatus? PrimaryOverride;
        public BackendFontStatus FallbackStatus = BackendFontStatus.Ready;
        public string ThrowAt;
        public bool InvalidMetrics;
        public BackendTextPolicy MeasuredPolicy, DrawnPolicy;
        public string MeasuredText, DrawnText;
        public BackendTextSize MeasuredSize, DrawnSize;
        public TextHost(string primary, string cause, string fallback) { this.primary = primary; this.cause = cause; this.fallback = fallback; }
        public BackendFontStatus FontStatus(string id, out string reason)
        {
            if (ThrowAt == "status") throw new InvalidOperationException("status failed");
            reason = id == primary ? cause : "fallback-missing";
            return id == primary ? (PrimaryOverride ?? (PrimaryReady ? BackendFontStatus.Ready : BackendFontStatus.Failed)) : id == fallback ? FallbackStatus : BackendFontStatus.Pending;
        }
        public BackendTextSize Measure(BackendTextPolicy policy, string text)
        { Measured++; if (ThrowAt == "measure") throw new InvalidOperationException("measure failed"); MeasuredPolicy = policy; MeasuredText = text; MeasuredSize = InvalidMetrics ? new BackendTextSize(double.NaN, 1) : new BackendTextSize(Math.Min(text.Length * policy.Scale, policy.WrapWidth), policy.WrapWidth); return MeasuredSize; }
        public void Draw(BackendTextPolicy policy, string text, BackendTextSize size)
        { Drawn++; if (ThrowAt == "draw") throw new InvalidOperationException("draw failed"); DrawnPolicy = policy; DrawnText = text; DrawnSize = size; }
    }
    private sealed class Lease : IDisposable
    {
        public int Releases;
        public Action Callback;
        public bool Throw;
        public void Dispose() { Releases++; Callback?.Invoke(); if (Throw) throw new InvalidOperationException("lease callback failed"); }
    }
    private sealed class ForgedResourceTicket : IBackendResourceTicket
    {
        public string Id => "forged";
        public System.Threading.CancellationToken Cancellation => default;
    }
    private static IBackendInstance Create(BackendProfile profile, BackendCapability[] required)
    {
        var ok = profile.Backend.TryCreate(profile.CreateDocument(), required, out var instance, out var error);
        if (!ok || instance == null || error != null)
        {
            instance?.Dispose();
            throw new InvalidOperationException("Valid document creation failed: " + error?.Code);
        }
        return instance;
    }
    private static void AttachCase(Exception error, string caseId)
    {
        if (!error.Data.Contains("case")) error.Data["case"] = caseId;
    }
    private static string CaseId(string scope, JsonElement item)
    {
        try { return scope + ":" + Id(item); } catch (Exception error) when (error is not OutOfMemoryException) { return scope + ":<unknown>"; }
    }
    public static ConformanceReport Run(BackendProfile profile, string fixtureDirectory)
    {
        try { return RunCore(profile, fixtureDirectory); }
        catch (Exception error) when (error is not OutOfMemoryException) { AttachCase(error, "profile-or-lifecycle"); throw; }
    }
    private static ConformanceReport RunCore(BackendProfile profile, string fixtureDirectory)
    {
        if (profile == null || profile.Backend == null || profile.CreateDocument == null) throw new ArgumentNullException(nameof(profile));
        if (string.IsNullOrWhiteSpace(fixtureDirectory)) throw new ArgumentException("Fixture directory is required.", nameof(fixtureDirectory));
        var wrongThreadTimeout = profile.WrongThreadTimeout ?? TimeSpan.FromSeconds(10);
        if (wrongThreadTimeout.TotalMilliseconds < 1 || wrongThreadTimeout.TotalMilliseconds > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(profile), "Wrong-thread timeout must be between 1 and 2147483647 milliseconds.");
        var skipped = new List<string> {
            "lifecycle:replacement-focus: not checked",
            "lifecycle:other-thread-other-members: only GetState checked",
            "lifecycle:disposed-other-members: only GetState and diagnostic TryReplace checked"
        };
        if (!profile.RenderFixtures && profile.UnsupportedRenderField != null) throw new ArgumentException("Render policy requires enabled render fixtures.", nameof(profile));
        Require(profile.Diagnostics == (profile.Backend is IBackendWithDiagnostics), "Diagnostic interface declaration does not match the backend.");
        var additional = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        var additionalCases = 0;
        if (profile.AdditionalCapabilities != null)
        foreach (var declared in profile.AdditionalCapabilities)
        {
            if (!BackendCapabilities.IsValidName(declared.Name) || !declared.Name.StartsWith("ext.", StringComparison.Ordinal) || declared.Version <= 0) throw new ArgumentException("Additional capabilities require a valid ext owner name and positive version.", nameof(profile));
            if (!additional.TryGetValue(declared.Name, out var versions)) { versions = new HashSet<int>(); additional.Add(declared.Name, versions); }
            if (!versions.Add(declared.Version)) throw new ArgumentException("Duplicate additional capability version.", nameof(profile));
        }
        var firstDocument = profile.CreateDocument();
        var secondDocument = profile.CreateDocument();
        if (firstDocument == null || secondDocument == null || firstDocument.root == null || secondDocument.root == null || firstDocument.root.layout == null || secondDocument.root.layout == null || ReferenceEquals(firstDocument, secondDocument) || ReferenceEquals(firstDocument.root, secondDocument.root) || ReferenceEquals(firstDocument.root.layout, secondDocument.root.layout))
            throw new ArgumentException("Document factory must return independent documents, roots and root layouts.", nameof(profile));
        var renderPolicies = new Dictionary<string, string>(StringComparer.Ordinal);
        if (profile.RenderFixtures)
        {
            using var renderFixture = Fixture(fixtureDirectory, "backend-render.json");
            foreach (var item in renderFixture.RootElement.EnumerateArray())
            {
                try
                {
                    var field = profile.UnsupportedRenderField?.Invoke(item);
                    if (field != null && !ContainsRenderField(RenderDocument(item), field)) throw new ArgumentException("Unsupported render field is absent from fixture " + Id(item) + ": " + field, nameof(profile));
                    if (!renderPolicies.TryAdd(Id(item), field)) throw new ArgumentException("Duplicate render fixture ID: " + Id(item), nameof(fixtureDirectory));
                }
                catch (Exception error) when (error is not OutOfMemoryException) { AttachCase(error, CaseId("render", item)); throw; }
            }
        }
        IBackend withoutRenderer = null;
        if (profile.CreateWithoutRenderer != null)
        {
            withoutRenderer = profile.CreateWithoutRenderer();
            if (withoutRenderer == null) throw new ArgumentException("Missing-renderer factory returned null.", nameof(profile));
        }
        foreach (var group in additional)
        {
            foreach (var version in group.Value)
            {
                using var accepted = Create(profile, new[] { new BackendCapability(group.Key, version) });
                additionalCases++;
            }
            var alternate = 1;
            while (group.Value.Contains(alternate) && alternate < int.MaxValue) alternate++;
            if (group.Value.Contains(alternate)) { skipped.Add("capability:" + group.Key + ": no unlisted positive version"); continue; }
            var ok = profile.Backend.TryCreate(profile.CreateDocument(), new[] { new BackendCapability(group.Key, alternate) }, out var instance, out var error);
            try { Require(!ok && instance == null && error != null && error.Code == "unsupported-capability-version" && error.Field == "capability" && error.Severity == "error", "Additional capability version rejection differs: " + group.Key); }
            finally { instance?.Dispose(); }
            additionalCases++;
        }
        int capability = 0, input = 0, diagnostics = 0, renderAccepted = 0, renderRejected = 0;
        using (var fixture = Fixture(fixtureDirectory, "backend-capabilities.json"))
        foreach (var item in fixture.RootElement.EnumerateArray())
        {
            try
            {
            var scope = item.GetProperty("scope").GetString();
            Require(scope == "runtime" || scope == "tool", "Unknown capability fixture scope: " + scope);
            if (scope == "tool") { skipped.Add("capability:" + Id(item) + ": tooltime"); continue; }
            var needsMissingRenderer = item.TryGetProperty("renderAvailable", out var available) && !available.GetBoolean();
            if (needsMissingRenderer && withoutRenderer == null) { skipped.Add("capability:" + Id(item) + ": needs configurable missing renderer"); continue; }
            var document = item.TryGetProperty("documentInvalid", out _) ? null : profile.CreateDocument();
            var requirements = Requirements(item.GetProperty("required"));
            if (item.GetProperty("expected").GetString() == "unsupported-capability" && requirements != null)
            {
                var collision = false;
                foreach (var requirement in requirements) if (requirement.Name != null && additional.ContainsKey(requirement.Name)) collision = true;
                if (collision) { skipped.Add("capability:" + Id(item) + ": fixture name is declared supported"); continue; }
            }
            var targetBackend = needsMissingRenderer ? withoutRenderer : profile.Backend;
            var ok = targetBackend.TryCreate(document, requirements, out var instance, out var error);
            var expected = item.GetProperty("expected").GetString();
            try
            {
                Require(ok == (expected == "ok"), "Capability outcome differs: " + Id(item));
                if (ok) Require(instance != null && error == null, "Capability success result differs: " + Id(item));
                else
                {
                    Require(instance == null && error != null && error.Code == expected && error.Field == item.GetProperty("field").GetString() && error.Severity == item.GetProperty("severity").GetString() && !string.IsNullOrEmpty(error.Cause), "Capability diagnostic differs: " + Id(item));
                    if (item.TryGetProperty("cause", out var cause)) Require(error.Cause == cause.GetString(), "Capability cause differs: " + Id(item));
                }
            }
            finally { instance?.Dispose(); }
            capability++;
            }
            catch (Exception caseError) when (caseError is not OutOfMemoryException) { AttachCase(caseError, CaseId("capability", item)); throw; }
        }
        var source = profile.CreateDocument();
        var rootId = source.root.id;
        var width = source.root.layout.width;
        var height = source.root.layout.height;
        var created = profile.Backend.TryCreate(source, Array.Empty<BackendCapability>(), out var first, out var creationError);
        {
            var instance = first;
            var threadTimedOut = false;
            try
            {
                Require(created && instance != null && creationError == null, "Valid lifecycle document creation failed.");
                using var other = Create(profile, Array.Empty<BackendCapability>());
                source.root.layout.width += 10;
                other.SetState("conformance", "other");
                instance.SetState("conformance", "value");
                Require(instance.GetState("conformance") == "value" && other.GetState("conformance") == "other", "Instance state isolation failed.");
                if (instance is IBackendInput baselineInput)
                    Require((profile.Pointer || !baselineInput.Supports(BackendCapabilities.Pointer)) && (profile.Keyboard || (!baselineInput.Supports(BackendCapabilities.KeyboardActivate) && !baselineInput.SupportsKey("Enter"))), "Input interface contradicts declared availability.");
                var sink = new RenderSink(); instance.SubmitFrame(sink);
                Require(sink.Commands.Length > 0 && sink.Commands[0].NodeId == rootId && sink.Commands[0].Bounds.Width == width && sink.Commands[0].Bounds.Height == height, "Root frame or document snapshot differs.");
                Require(!instance.TryReplace(null, out var error) && error != null && error.Code == "invalid-document" && instance.GetState("conformance") == "value", "Rejected replacement changed state.");
                var replacement = profile.CreateDocument();
                Require(instance.TryReplace(replacement, out error) && error == null, "Valid replacement failed.");
                var replacedFrame = new RenderSink(); instance.SubmitFrame(replacedFrame);
                Require(replacedFrame.Commands.Length > 0 && replacedFrame.Commands[0].NodeId == replacement.root.id && replacedFrame.Commands[0].Bounds.Width == replacement.root.layout.width && replacedFrame.Commands[0].Bounds.Height == replacement.root.layout.height, "Valid replacement frame differs.");
                skipped.Add("lifecycle:changed-replacement-frame: no alternate fixture document");
                var wrongThreadRejected = false;
                Exception wrongThreadError = null;
                var thread = new System.Threading.Thread(() => { try { instance.GetState("conformance"); } catch (InvalidOperationException) { wrongThreadRejected = true; } catch (Exception error) { wrongThreadError = error; } }) { IsBackground = true };
                thread.Start();
                if (!thread.Join(wrongThreadTimeout))
                {
                    threadTimedOut = true;
                    throw Failure("thread-timeout", "lifecycle:wrong-thread", "Other-thread check timed out; active instance was not disposed.");
                }
                if (wrongThreadError != null) throw Failure("thread-exception", "lifecycle:wrong-thread", "Other-thread check raised an unexpected exception.", wrongThreadError);
                Require(wrongThreadRejected, "Instance accepted a call from another thread.");
                instance.Dispose(); instance.Dispose();
                var disposedRejected = false;
                try { instance.GetState("conformance"); } catch (ObjectDisposedException) { disposedRejected = true; }
                Require(disposedRejected, "Disposed instance accepted a call.");
            }
            finally { if (!threadTimedOut) instance?.Dispose(); }
        }
        using (var fixture = Fixture(fixtureDirectory, "backend-input.json"))
        foreach (var item in fixture.RootElement.EnumerateArray())
        {
            try
            {
            if (!profile.Pointer && !profile.Keyboard) { skipped.Add("input:" + Id(item) + ": no input declared"); continue; }
            var fixturePointer = !item.TryGetProperty("pointerAvailable", out var pointer) || pointer.GetBoolean();
            var fixtureKeyboard = !item.TryGetProperty("keyboardAvailable", out var keyboard) || keyboard.GetBoolean();
            if (fixturePointer != profile.Pointer || fixtureKeyboard != profile.Keyboard) { skipped.Add("input:" + Id(item) + ": requires different availability"); continue; }
            var requested = new List<BackendCapability>();
            if (profile.Pointer) requested.Add(BackendCapabilities.Pointer);
            if (profile.Keyboard) requested.Add(BackendCapabilities.KeyboardActivate);
            using var instance = Create(profile, requested.ToArray());
            Require(instance is IBackendInput, "Declared input interface is absent.");
            var service = (IBackendInput)instance;
            Require(service.Supports(BackendCapabilities.Pointer) == profile.Pointer && service.Supports(BackendCapabilities.KeyboardActivate) == profile.Keyboard && service.SupportsKey("Enter") == profile.Keyboard && !service.SupportsKey("Escape") && !service.SupportsKey(null) && !service.Supports(default), "Input support query differs.");
            var actions = new List<BackendInput>();
            foreach (var action in item.GetProperty("actions").EnumerateArray())
            {
                var kind = action.GetProperty("kind").GetString();
                actions.Add(kind switch { "pointer" => BackendInput.PointerClick(Coordinate(action.GetProperty("x")), Coordinate(action.GetProperty("y"))), "key" => BackendInput.KeyDown(action.GetProperty("key").GetString()), "unknown" => default, _ => throw new InvalidDataException("Unknown input fixture kind: " + kind) });
            }
            var buffer = new BackendEvent[item.GetProperty("capacity").GetInt32()];
            for (int i = 0; i < buffer.Length; i++) buffer[i] = new BackendEvent("sentinel", "unchanged");
            var ok = service.TryDispatch(actions.ToArray(), buffer, out var count, out var error);
            var expected = item.GetProperty("result").GetString();
            Require(ok == (expected == "ok") && count == item.GetProperty("count").GetInt32(), "Input outcome differs: " + Id(item));
            if (!ok)
            {
                Require(error != null && error.Code == expected && error.Severity == "error" && error.Field == item.GetProperty("field").GetString() && error.Cause != null && error.Cause.Contains(item.GetProperty("cause").GetString()), "Input diagnostic differs: " + Id(item));
                if (item.TryGetProperty("failureIndex", out var failureIndex)) Require(error.Cause.EndsWith($" (input[{failureIndex.GetInt32()}])", StringComparison.Ordinal), "Input index differs: " + Id(item));
                foreach (var value in buffer) Require(value.Id == "sentinel" && value.Event == "unchanged", "Failed input changed output: " + Id(item));
            }
            else
            {
                Require(error == null, "Successful input returned a diagnostic: " + Id(item));
                var expectedEvents = item.GetProperty("events");
                Require(expectedEvents.GetArrayLength() == count, "Input event count differs: " + Id(item));
                for (int i = 0; i < count; i++) Require(buffer[i].Id == expectedEvents[i].GetProperty("id").GetString() && buffer[i].Event == expectedEvents[i].GetProperty("event").GetString(), "Input event differs: " + Id(item));
                for (int i = count; i < buffer.Length; i++) Require(buffer[i].Id == "sentinel" && buffer[i].Event == "unchanged", "Unused output changed: " + Id(item));
            }
            var focus = item.GetProperty("focus");
            Require(service.FocusedId == (focus.ValueKind == JsonValueKind.Null ? null : focus.GetString()), "Input focus differs: " + Id(item));
            if (expected == "buffer-too-small")
            {
                var retryExpectation = item.GetProperty("retry");
                var retryEvents = retryExpectation.GetProperty("events");
                var retryFocus = retryExpectation.GetProperty("focus");
                var retry = new BackendEvent[count];
                Require(retryEvents.GetArrayLength() == count && service.TryDispatch(actions.ToArray(), retry, out var written, out var retryError) && retryError == null && written == count && service.FocusedId == (retryFocus.ValueKind == JsonValueKind.Null ? null : retryFocus.GetString()), "Input retry failed: " + Id(item));
                for (var i = 0; i < count; i++) Require(retry[i].Id == retryEvents[i].GetProperty("id").GetString() && retry[i].Event == retryEvents[i].GetProperty("event").GetString(), "Input retry event differs: " + Id(item));
            }
            input++;
            }
            catch (Exception caseError) when (caseError is not OutOfMemoryException) { AttachCase(caseError, CaseId("input", item)); throw; }
        }
        foreach (var capabilityDeclaration in new[] { (BackendCapabilities.Pointer, profile.Pointer), (BackendCapabilities.KeyboardActivate, profile.Keyboard) })
        {
            var ok = profile.Backend.TryCreate(profile.CreateDocument(), new[] { capabilityDeclaration.Item1 }, out var instance, out var error);
            try
            {
                if (capabilityDeclaration.Item2) Require(ok && instance != null && error == null && instance is IBackendInput, "Declared input capability unavailable: " + capabilityDeclaration.Item1.Name);
                else Require(!ok && instance == null && error != null && error.Code == "unsupported-capability", "Undeclared input was accepted: " + capabilityDeclaration.Item1.Name);
            }
            finally { instance?.Dispose(); }
        }
        if (profile.Text)
        {
            var ok = profile.Backend.TryCreate(profile.CreateDocument(), new[] { BackendCapabilities.Text }, out var textInstance, out var textError);
            using (textInstance)
            {
                Require(ok && textInstance is IBackendText && textError == null, "Declared text capability unavailable.");
                var host = new TextHost("primary", "missing", "fallback") { PrimaryReady = true };
                var session = ((IBackendText)textInstance).CreateTextSession(host, BackendTextPolicy.Create("primary", 1.5, 40), null);
                Require(session.TryPrepare("ready", out var prepared, out textError) && textError == null && prepared != null && session.TryDraw(prepared, out textError) && textError == null && host.Measured == 1 && host.Drawn == 1 && host.MeasuredPolicy.FontId == "primary" && host.MeasuredPolicy.Scale == 1.5 && host.MeasuredPolicy.WrapWidth == 40 && host.DrawnPolicy.FontId == "primary" && host.DrawnPolicy.Scale == 1.5 && host.DrawnPolicy.WrapWidth == 40 && host.MeasuredText == "ready" && host.MeasuredText == host.DrawnText && host.MeasuredSize.Width == host.DrawnSize.Width && host.MeasuredSize.Height == host.DrawnSize.Height, "Ready text behavior differs.");
                textInstance.Dispose();
                var disposed = false;
                try { session.TryDraw(prepared, out _); } catch (ObjectDisposedException) { disposed = true; }
                Require(disposed, "Disposed text session accepted a token.");
            }
            VerifyTextFailures(profile, fixtureDirectory);
            var unsupportedVersion = new BackendCapability(BackendCapabilities.Text.Name, 2);
            ok = profile.Backend.TryCreate(profile.CreateDocument(), new[] { unsupportedVersion }, out textInstance, out textError);
            try { Require(!ok && textInstance == null && textError != null && textError.Code == "unsupported-capability-version" && textError.Field == "capability", "Text capability version rejection differs."); }
            finally { textInstance?.Dispose(); }
        }
        var resourceCases = 0;
        if (profile.Resource)
        {
            VerifyResourceLifecycle(profile, wrongThreadTimeout);
            resourceCases = VerifyResourceFixture(profile, fixtureDirectory);
        }
        else skipped.Add("resource:lifecycle-fixture: not declared");
        using (var fixture = Fixture(fixtureDirectory, "backend-diagnostics.json"))
        foreach (var item in fixture.RootElement.EnumerateArray())
        {
            try
            {
            var operation = item.GetProperty("operation").GetString();
            if (operation == "font-fallback" && profile.Text && profile.Diagnostics)
            {
                var mode = item.GetProperty("sink").GetString();
                var sink = mode == "none" ? null : new DiagnosticSink { ThrowAt = mode == "throw-first" ? 1 : mode == "throw-second" ? 2 : 0 };
                var host = new TextHost(item.GetProperty("primaryId").GetString(), item.GetProperty("primaryCause").GetString(), item.GetProperty("fallbackId").GetString());
                var ok = ((IBackendWithDiagnostics)profile.Backend).TryCreateWithDiagnostics(profile.CreateDocument(), new[] { BackendCapabilities.Text }, sink, out var instance, out var error);
                using (instance)
                {
                    Require(ok && instance is IBackendText && error == null, "Text capability creation failed: " + Id(item));
                    var session = ((IBackendText)instance).CreateTextSession(host, BackendTextPolicy.Create(item.GetProperty("primaryId").GetString(), 1.5, 40), item.GetProperty("fallbackId").GetString());
                    ok = session.TryPrepare(item.GetProperty("text").GetString(), out var prepared, out error);
                    var expected = item.GetProperty("expectedCode").GetString();
                    Require(ok == (expected == "ok") && host.Measured == item.GetProperty("measured").GetInt32() && (ok ? prepared != null && error == null : prepared == null && error != null && error.Code == expected && error.Field == "font" && error.Severity == "error" && error.Cause != null && error.Cause.Contains(item.GetProperty("primaryCause").GetString()) && error.Cause.Contains(item.GetProperty("fallbackId").GetString())), "Text fallback differs: " + Id(item));
                    var expectedCodes = item.GetProperty("emittedCodes");
                    Require((sink?.Seen.Count ?? 0) == expectedCodes.GetArrayLength(), "Text warning count differs: " + Id(item));
                    for (var i = 0; i < expectedCodes.GetArrayLength(); i++)
                    {
                        var warning = sink.Seen[i];
                        var expectedCause = i == 0 ? item.GetProperty("primaryCause").GetString() : item.GetProperty("fallbackId").GetString();
                        Require(warning.Code == expectedCodes[i].GetString() && warning.Severity == "warning" && warning.Field == "font" && warning.Cause == expectedCause, "Text warning differs: " + Id(item));
                    }
                    if (ok)
                    {
                        Require(session.TryDraw(prepared, out error) && error == null && host.Drawn == 1 && host.MeasuredPolicy.FontId == item.GetProperty("fallbackId").GetString() && host.MeasuredPolicy.Scale == 1.5 && host.MeasuredPolicy.WrapWidth == 40 && host.MeasuredText == item.GetProperty("text").GetString() && host.DrawnPolicy.FontId == host.MeasuredPolicy.FontId && host.DrawnPolicy.Scale == host.MeasuredPolicy.Scale && host.DrawnPolicy.WrapWidth == host.MeasuredPolicy.WrapWidth && host.DrawnText == host.MeasuredText && host.DrawnSize.Width == host.MeasuredSize.Width && host.DrawnSize.Height == host.MeasuredSize.Height, "Text measure and draw differ: " + Id(item));
                        var other = ((IBackendText)instance).CreateTextSession(host, BackendTextPolicy.Create(item.GetProperty("primaryId").GetString(), 1.5, 40), item.GetProperty("fallbackId").GetString());
                        var rejected = false;
                        try { other.TryDraw(prepared, out _); } catch (ArgumentException) { rejected = true; }
                        Require(rejected, "Foreign text token was accepted: " + Id(item));
                        Require(instance.TryReplace(profile.CreateDocument(), out error) && error == null, "Text document replacement failed: " + Id(item));
                        rejected = false;
                        try { session.TryDraw(prepared, out _); } catch (InvalidOperationException staleError) when (staleError is not ObjectDisposedException) { rejected = true; }
                        Require(rejected, "Stale text token was accepted: " + Id(item));
                    }
                }
                diagnostics++;
                continue;
            }
            if (operation == "resource-fallback" && profile.Resource && profile.Diagnostics)
            {
                var resourceMode = item.GetProperty("sink").GetString();
                var resourceSink = resourceMode == "none" ? null : new DiagnosticSink { ThrowAt = resourceMode == "throw-first" ? 1 : 0 };
                var resourceCreated = ((IBackendWithDiagnostics)profile.Backend).TryCreateWithDiagnostics(profile.CreateDocument(), new[] { BackendCapabilities.Resource }, resourceSink, out var resourceInstance, out var resourceError);
                using (resourceInstance)
                {
                    Require(resourceCreated && resourceInstance is IBackendResources && resourceError == null, "Resource capability creation failed: " + Id(item));
                    var slot = ((IBackendResources)resourceInstance).ResourcesFor("image");
                    var reentryBlocked = false;
                    if (resourceSink != null && resourceMode == "observe" && !item.GetProperty("stale").GetBoolean())
                        resourceSink.Callback = () => { try { resourceInstance.GetState("reentry"); } catch (InvalidOperationException error) when (error is not ObjectDisposedException) { reentryBlocked = true; } };
                    var ticket = slot.Begin(item.GetProperty("primaryId").GetString(), item.GetProperty("fallbackId").GetString());
                    if (item.GetProperty("stale").GetBoolean())
                    {
                        Require(resourceInstance.TryReplace(profile.CreateDocument(), out resourceError) && resourceError == null && ticket.Cancellation.IsCancellationRequested, "Resource replacement did not invalidate the request: " + Id(item));
                    }
                    var result = slot.CompleteFailure(ticket, item.GetProperty("primaryCause").GetString());
                    var expected = item.GetProperty("expectedCode").GetString();
                    var actual = result.Outcome == BackendResourceOutcome.Retry ? "retry" : result.Outcome == BackendResourceOutcome.Ignored ? "ignored" : result.Diagnostic?.Code;
                    Require(actual == expected && (result.Outcome == BackendResourceOutcome.Retry ? result.Ticket != null && result.Ticket.Id == item.GetProperty("fallbackId").GetString() && result.Diagnostic == null : result.Ticket == null) && (result.Diagnostic == null || (result.Diagnostic.Severity == "error" && result.Diagnostic.Field == "resource" && result.Diagnostic.Cause != null && result.Diagnostic.Cause.Contains(item.GetProperty("primaryCause").GetString()) && result.Diagnostic.Cause.Contains(item.GetProperty("fallbackId").GetString()))) && (result.Outcome == BackendResourceOutcome.Retry ? 1 : 0) == item.GetProperty("started").GetInt32(), "Resource fallback differs: " + Id(item));
                    if (resourceSink != null && resourceMode == "observe" && !item.GetProperty("stale").GetBoolean()) Require(reentryBlocked, "Resource diagnostic reentry was accepted.");
                    var expectedCodes = item.GetProperty("emittedCodes");
                    Require((resourceSink?.Seen.Count ?? 0) == expectedCodes.GetArrayLength(), "Resource warning count differs: " + Id(item));
                    for (var index = 0; index < expectedCodes.GetArrayLength(); index++)
                    {
                        var warning = resourceSink.Seen[index];
                        Require(warning.Code == expectedCodes[index].GetString() && warning.Severity == "warning" && warning.Field == "resource" && warning.Cause == item.GetProperty("emittedCauses")[index].GetString(), "Resource warning differs: " + Id(item));
                    }
                    var primaryCause = item.GetProperty("primaryCause").GetString();
                    var preserved = (result.Diagnostic?.Cause?.Contains(primaryCause) ?? false) || (resourceSink?.Seen.Any(value => value.Cause != null && value.Cause.Contains(primaryCause)) ?? false);
                    Require(preserved == item.GetProperty("primaryCausePreserved").GetBoolean(), "Resource primary cause observation differs: " + Id(item));
                    if (result.Outcome == BackendResourceOutcome.Retry)
                    {
                        var retryLease = new Lease();
                        var completed = slot.CompleteSuccess(result.Ticket, retryLease);
                        Require(completed.Outcome == BackendResourceOutcome.Applied && completed.Diagnostic == null && ReferenceEquals(slot.Current, retryLease) && slot.CurrentId == item.GetProperty("fallbackId").GetString() && retryLease.Releases == 0, "Retry resource success differs: " + Id(item));
                        var failedPrimary = slot.Begin(item.GetProperty("primaryId").GetString(), item.GetProperty("fallbackId").GetString());
                        var secondRetry = slot.CompleteFailure(failedPrimary, item.GetProperty("primaryCause").GetString());
                        Require(secondRetry.Outcome == BackendResourceOutcome.Retry && secondRetry.Ticket != null, "Second resource fallback request differs: " + Id(item));
                        var failedRetry = slot.CompleteFailure(secondRetry.Ticket, "fallback missing");
                        Require(failedRetry.Outcome == BackendResourceOutcome.Rejected && failedRetry.Ticket == null && failedRetry.Diagnostic != null && failedRetry.Diagnostic.Code == "resource-failed" && failedRetry.Diagnostic.Field == "resource" && failedRetry.Diagnostic.Cause == "fallback missing" && ReferenceEquals(slot.Current, retryLease) && resourceSink.Seen.Count == expectedCodes.GetArrayLength() * 2, "Retry resource failure differs: " + Id(item));
                        resourceInstance.Dispose();
                        Require(retryLease.Releases == 1, "Retry resource lease was not released: " + Id(item));
                    }
                }
                diagnostics++;
                continue;
            }
            if (operation != "create")
            {
                var reason = operation == "font-fallback" ? (profile.Text ? "diagnostic sink not declared" : "text not declared") : operation == "resource-fallback" ? (profile.Resource ? "diagnostic sink not declared" : "resource not declared") : "unknown optional operation";
                skipped.Add("diagnostics:" + Id(item) + ": " + reason);
                continue;
            }
            if (!profile.Diagnostics) { skipped.Add("diagnostics:" + Id(item) + ": not declared"); continue; }
            {
            Require(profile.Backend is IBackendWithDiagnostics, "Declared diagnostic interface is absent.");
            var mode = item.GetProperty("sink").GetString();
            var sink = mode == "none" ? null : new DiagnosticSink { Throw = mode == "throw" };
            var document = profile.CreateDocument(); document.version = item.GetProperty("documentVersion").GetInt32();
            var ok = ((IBackendWithDiagnostics)profile.Backend).TryCreateWithDiagnostics(document, Array.Empty<BackendCapability>(), sink, out var instance, out var error);
            try
            {
                Require(!ok && instance == null && error != null && error.Code == item.GetProperty("expectedCode").GetString() && error.Field == item.GetProperty("field").GetString() && error.Severity == "error" && error.Cause != null && error.Cause.Contains(item.GetProperty("cause").GetString()) && (sink?.Seen.Count ?? 0) == item.GetProperty("emitted").GetInt32(), "Diagnostic fixture differs: " + Id(item));
                if (sink != null && sink.Seen.Count > 0)
                {
                    var observed = sink.Seen[0];
                    Require(observed != null && observed.Code == "unsupported-version" && observed.Severity == "error" && observed.Field == "version" && observed.Cause == item.GetProperty("observedCause").GetString(), "Observed diagnostic differs: " + Id(item));
                }
            }
            finally { instance?.Dispose(); }
            diagnostics++;
            }
            }
            catch (Exception caseError) when (caseError is not OutOfMemoryException) { AttachCase(caseError, CaseId("diagnostics", item)); throw; }
        }
        if (profile.Resource && profile.Diagnostics)
        {
            var lateSink = new DiagnosticSink();
            var createdResource = ((IBackendWithDiagnostics)profile.Backend).TryCreateWithDiagnostics(profile.CreateDocument(), new[] { BackendCapabilities.Resource }, lateSink, out var lateInstance, out var lateError);
            using (lateInstance)
            {
                Require(createdResource && lateInstance is IBackendResources && lateError == null, "Resource diagnostic lifecycle creation failed.");
                var lateSlot = ((IBackendResources)lateInstance).ResourcesFor("late");
                var lateTicket = lateSlot.Begin("primary", "fallback");
                lateInstance.Dispose();
                Require(lateTicket.Cancellation.IsCancellationRequested, "Resource disposal did not cancel the request.");
                var lateFailure = lateSlot.CompleteFailure(lateTicket, "late failure");
                Require(lateFailure.Outcome == BackendResourceOutcome.Ignored && lateFailure.Diagnostic == null && lateSink.Seen.Count == 0, "Resource sink called after disposal.");
                var lateLease = new Lease();
                var lateSuccess = lateSlot.CompleteSuccess(lateTicket, lateLease);
                Require(lateSuccess.Outcome == BackendResourceOutcome.Ignored && lateLease.Releases == 1 && lateSink.Seen.Count == 0, "Late resource success after disposal differs.");
            }
        }
        if (profile.Resource) { VerifyResourceCallbacks(profile); VerifySameSlotCleanupFailures(profile); }
        if (profile.Diagnostics)
        {
            var diagnosticBackend = (IBackendWithDiagnostics)profile.Backend;
            var sink = new DiagnosticSink();
            var ok = diagnosticBackend.TryCreateWithDiagnostics(profile.CreateDocument(), Array.Empty<BackendCapability>(), sink, out var instance, out var error);
            using (instance)
            {
                Require(ok && instance != null && error == null && sink.Seen.Count == 0, "Diagnostic lifecycle creation failed.");
                instance.SetState("conformance", "before");
                var blocked = false;
                sink.Callback = () => { try { instance.SetState("conformance", "changed"); } catch (InvalidOperationException) { blocked = true; } };
                Require(!instance.TryReplace(null, out error) && error != null && error.Code == "invalid-document" && blocked && instance.GetState("conformance") == "before" && sink.Seen.Count == 1 && sink.Seen[0].Code == error.Code, "Diagnostic reentry or replacement differs.");
                Require(instance.TryReplace(profile.CreateDocument(), out error) && error == null && sink.Seen.Count == 1, "Successful replacement diagnostic differs.");
                instance.SetState("conformance", "before");
                sink.Throw = true;
                Require(!instance.TryReplace(null, out error) && error != null && error.Code == "invalid-document" && error.Cause != null && error.Cause.Contains("sink failed") && instance.GetState("conformance") == "before" && sink.Seen.Count == 2, "Diagnostic sink failure differs.");
                instance.Dispose();
                var rejected = false;
                try { instance.TryReplace(null, out error); } catch (ObjectDisposedException) { rejected = true; }
                Require(rejected && sink.Seen.Count == 2, "Disposed instance reported a diagnostic.");
            }
        }
        if (profile.Diagnostics && (profile.Pointer || profile.Keyboard))
        {
            var diagSink = new DiagnosticSink();
            var requested = new[] { profile.Pointer ? BackendCapabilities.Pointer : BackendCapabilities.KeyboardActivate };
            var ok = ((IBackendWithDiagnostics)profile.Backend).TryCreateWithDiagnostics(profile.CreateDocument(), requested, diagSink, out var inputInstance, out var error);
            using (inputInstance)
            {
                Require(ok && inputInstance is IBackendInput && error == null, "Diagnostic input creation failed.");
                var service = (IBackendInput)inputInstance;
                var action = profile.Pointer ? BackendInput.PointerClick(double.NaN, 0) : BackendInput.KeyDown("Escape");
                var expectedCode = profile.Pointer ? "invalid-input" : "unsupported-key";
                var expectedField = profile.Pointer ? "pointer" : "key";
                var buffer = new[] { new BackendEvent("sentinel", "unchanged") };
                Require(!service.TryDispatch(new[] { action }, buffer, out var count, out error) && count == 0 && error != null && error.Code == expectedCode && error.Field == expectedField && error.Severity == "error" && diagSink.Seen.Count == 1 && diagSink.Seen[0].Code == expectedCode && buffer[0].Id == "sentinel" && service.FocusedId == null, "Input diagnostic sink differs.");
                diagSink.Throw = true;
                Require(!service.TryDispatch(new[] { action }, buffer, out count, out error) && count == 0 && error != null && error.Code == expectedCode && error.Cause != null && error.Cause.Contains("sink failed") && diagSink.Seen.Count == 2 && buffer[0].Id == "sentinel" && service.FocusedId == null, "Input diagnostic sink failure differs.");
            }
            skipped.Add("diagnostics:input-buffer: not checked");
        }
        else skipped.Add("diagnostics:input: diagnostic sink or input unavailable");
        using (var fixture = Fixture(fixtureDirectory, "backend-render.json"))
        foreach (var item in fixture.RootElement.EnumerateArray())
        {
            try
            {
            if (!profile.RenderFixtures) { skipped.Add("render:" + Id(item) + ": fixture document unsupported"); continue; }
            var rejectedField = renderPolicies[Id(item)];
            var document = RenderDocument(item);
            var expected = rejectedField == null ? "ok" : "unsupported-feature";
            var ok = profile.Backend.TryCreate(document, Array.Empty<BackendCapability>(), out var instance, out var error);
            try
            {
                Require(ok == (expected == "ok"), "Render outcome differs: " + Id(item));
                if (!ok)
                {
                    Require(instance == null && error != null && error.Code == expected && error.Severity == "error" && error.Field == rejectedField && error.NodeId == "root" && !string.IsNullOrEmpty(error.Cause), "Render diagnostic differs: " + Id(item));
                    using var current = Create(profile, Array.Empty<BackendCapability>());
                    current.SetState("conformance", "before");
                    var before = new RenderSink(); current.SubmitFrame(before);
                    Require(!current.TryReplace(document, out var replacementError) && replacementError != null && replacementError.Code == expected && replacementError.Severity == "error" && replacementError.Field == rejectedField && replacementError.NodeId == "root" && !string.IsNullOrEmpty(replacementError.Cause) && current.GetState("conformance") == "before", "Rejected render replacement changed state: " + Id(item));
                    var after = new RenderSink(); current.SubmitFrame(after);
                    Require(before.Commands.Length == after.Commands.Length, "Rejected render replacement changed frame length: " + Id(item));
                    for (var index = 0; index < before.Commands.Length; index++) Require(before.Commands[index].Equals(after.Commands[index]), "Rejected render replacement changed frame: " + Id(item));
                }
                else
                {
                    Require(instance != null && error == null, "Render creation result differs: " + Id(item));
                    var sink = new RenderSink(); instance.SubmitFrame(sink);
                    Require(sink.Commands.Length == 1, "Render command count differs: " + Id(item));
                    var command = sink.Commands[0];
                    Require(command.NodeId == "root" && command.Kind == "panel" && command.Bounds.X == 0 && command.Bounds.Y == 0 && command.Bounds.Width == 100 && command.Bounds.Height == 80 && command.Clip.X == 0 && command.Clip.Y == 0 && command.Clip.Width == 100 && command.Clip.Height == 80 && command.Visible && command.Background == item.GetProperty("background").GetString() && command.Image.Source == item.GetProperty("image").GetString() && command.Image.Tint == item.GetProperty("tint").GetString() && command.Text.Color == item.GetProperty("color").GetString(), "Render command differs: " + Id(item));
                    var hasExtra = item.TryGetProperty("extra", out var extra);
                    var text = hasExtra && extra.TryGetProperty("bind", out var binding) ? binding.GetString() : hasExtra && extra.TryGetProperty("text", out var literal) ? literal.GetString() : null;
                    var icon = hasExtra && extra.TryGetProperty("icon", out var iconValue) ? iconValue.GetString() : null;
                    var size = hasExtra && extra.TryGetProperty("fontSize", out var sizeValue) ? (double?)sizeValue.GetDouble() : null;
                    var horizontal = hasExtra && extra.TryGetProperty("textAlign", out var horizontalValue) ? horizontalValue.GetString() : null;
                    var vertical = hasExtra && extra.TryGetProperty("verticalAlign", out var verticalValue) ? verticalValue.GetString() : null;
                    Require(command.Text.Text == text && command.Text.Icon == icon && command.Text.FontSize == size && command.Text.TextAlign == horizontal && command.Text.VerticalAlign == vertical, "Render text presentation differs: " + Id(item));
                    var slice = item.GetProperty("slice");
                    Require(command.Image.Slice.HasValue == (slice.ValueKind != JsonValueKind.Null), "Render slice presence differs: " + Id(item));
                    if (command.Image.Slice.HasValue) { var actual = command.Image.Slice.Value; Require(actual.Left == slice[0].GetDouble() && actual.Top == slice[1].GetDouble() && actual.Right == slice[2].GetDouble() && actual.Bottom == slice[3].GetDouble(), "Render slice differs: " + Id(item)); }
                }
            }
            finally { instance?.Dispose(); }
            if (ok) renderAccepted++; else renderRejected++;
            }
            catch (Exception caseError) when (caseError is not OutOfMemoryException) { AttachCase(caseError, CaseId("render", item)); throw; }
        }
        return new ConformanceReport(capability, additionalCases, input, diagnostics, renderAccepted, renderRejected, skipped.AsReadOnly(), resourceCases);
    }
    private static void VerifyResourceCallbacks(BackendProfile profile)
    {
        // A failed release leaves neither lease active and does not invoke release twice.
        using (var instance = Create(profile, new[] { BackendCapabilities.Resource }))
        {
            var slot = ((IBackendResources)instance).ResourcesFor("release");
            var blocked = false;
            var oldLease = new Lease { Throw = true, Callback = () => { try { instance.GetState("reentry"); } catch (InvalidOperationException) { blocked = true; } } };
            Require(slot.CompleteSuccess(slot.Begin("old", null), oldLease).Outcome == BackendResourceOutcome.Applied, "Resource callback setup failed.");
            var next = new Lease();
            var failed = false;
            try { slot.CompleteSuccess(slot.Begin("new", null), next); }
            catch (InvalidOperationException error) when (error.Message.Contains("lease callback failed")) { failed = true; }
            Require(failed && blocked && oldLease.Releases == 1 && next.Releases == 1 && slot.Current == null, "Resource release exception was swallowed.");
        }
        // Begin invalidates the old request before invoking cancellation callbacks.
        using (var instance = Create(profile, new[] { BackendCapabilities.Resource }))
        {
            var slot = ((IBackendResources)instance).ResourcesFor("cancel-callback");
            var active = new Lease();
            Require(slot.CompleteSuccess(slot.Begin("active", null), active).Outcome == BackendResourceOutcome.Applied, "Cancellation callback setup failed.");
            var pending = slot.Begin("pending", null);
            var blocked = false;
            using var registration = pending.Cancellation.Register(() => { try { instance.GetState("reentry"); } catch (InvalidOperationException) { blocked = true; } throw new InvalidOperationException("cancel callback failed"); });
            var failed = false;
            try { slot.Begin("replacement", null); }
            catch (Exception error) when (error is not OutOfMemoryException && (error is AggregateException aggregate ? aggregate.Flatten().InnerExceptions.Any(e => e.Message.Contains("cancel callback failed")) : error.Message.Contains("cancel callback failed"))) { failed = true; }
            Require(failed && blocked && pending.Cancellation.IsCancellationRequested && slot.Cancel().Outcome == BackendResourceOutcome.Ignored && ReferenceEquals(slot.Current, active) && active.Releases == 0, "Cancellation callback exception was swallowed.");
            var next = new Lease();
            Require(slot.CompleteSuccess(slot.Begin("recovered", null), next).Outcome == BackendResourceOutcome.Applied && active.Releases == 1 && ReferenceEquals(slot.Current, next), "Resource slot did not recover after cancellation failure.");
        }
        // Failed cleanup across different slots is aggregated; the candidate document is not committed.
        using (var instance = Create(profile, new[] { BackendCapabilities.Resource }))
        {
            var resources = (IBackendResources)instance;
            var pendingSlot = resources.ResourcesFor("pending-callback");
            var releaseSlot = resources.ResourcesFor("release-callback");
            var pending = pendingSlot.Begin("pending", null);
            var cancelBlocked = false;
            using var registration = pending.Cancellation.Register(() => { try { instance.GetState("reentry"); } catch (InvalidOperationException) { cancelBlocked = true; } throw new InvalidOperationException("cancel callback failed"); });
            var releaseBlocked = false;
            var lease = new Lease { Throw = true, Callback = () => { try { instance.GetState("reentry"); } catch (InvalidOperationException) { releaseBlocked = true; } } };
            Require(releaseSlot.CompleteSuccess(releaseSlot.Begin("active", null), lease).Outcome == BackendResourceOutcome.Applied, "Replacement callback setup failed.");
            var before = new RenderSink(); instance.SubmitFrame(before);
            var nextDocument = profile.CreateDocument(); nextDocument.root.id += "-next";
            var failed = false;
            try { instance.TryReplace(nextDocument, out _); }
            catch (AggregateException error)
            {
                var causes = error.Flatten().InnerExceptions;
                failed = causes.Any(e => e.Message.Contains("cancel callback failed")) && causes.Any(e => e.Message.Contains("lease callback failed"));
            }
            var after = new RenderSink(); instance.SubmitFrame(after);
            Require(failed && cancelBlocked && releaseBlocked && pending.Cancellation.IsCancellationRequested && lease.Releases == 1 && before.Commands.Length > 0 && after.Commands.Length > 0 && before.Commands[0].NodeId == after.Commands[0].NodeId, "Resource replacement callback failure differs.");
        }
        // Disposal still marks the instance closed and late owned success is released.
        {
            var instance = Create(profile, new[] { BackendCapabilities.Resource });
            var resources = (IBackendResources)instance;
            var pendingSlot = resources.ResourcesFor("pending-dispose");
            var releaseSlot = resources.ResourcesFor("release-dispose");
            var pending = pendingSlot.Begin("pending", null);
            var cancelBlocked = false;
            using var registration = pending.Cancellation.Register(() => { try { instance.GetState("reentry"); } catch (InvalidOperationException) { cancelBlocked = true; } throw new InvalidOperationException("cancel callback failed"); });
            var releaseBlocked = false;
            var lease = new Lease { Throw = true, Callback = () => { try { instance.GetState("reentry"); } catch (InvalidOperationException) { releaseBlocked = true; } } };
            Require(releaseSlot.CompleteSuccess(releaseSlot.Begin("active", null), lease).Outcome == BackendResourceOutcome.Applied, "Disposal callback setup failed.");
            var failed = false;
            try { instance.Dispose(); }
            catch (AggregateException error)
            {
                var causes = error.Flatten().InnerExceptions;
                failed = causes.Any(e => e.Message.Contains("cancel callback failed")) && causes.Any(e => e.Message.Contains("lease callback failed"));
            }
            var closed = false;
            try { instance.GetState("closed"); } catch (ObjectDisposedException) { closed = true; }
            var late = new Lease();
            Require(failed && closed && cancelBlocked && releaseBlocked && pending.Cancellation.IsCancellationRequested && lease.Releases == 1 && pendingSlot.CompleteSuccess(pending, late).Outcome == BackendResourceOutcome.Ignored && late.Releases == 1, "Resource disposal callback failure differs.");
            instance.Dispose();
        }
    }
    private static void VerifySameSlotCleanupFailures(BackendProfile profile)
    {
        foreach (var dispose in new[] { false, true })
        {
            var instance = Create(profile, new[] { BackendCapabilities.Resource });
            var slot = ((IBackendResources)instance).ResourcesFor("same-slot");
            var releaseBlocked = false;
            var lease = new Lease { Throw = true, Callback = () => { try { instance.GetState("reentry"); } catch (InvalidOperationException) { releaseBlocked = true; } } };
            Require(slot.CompleteSuccess(slot.Begin("active", null), lease).Outcome == BackendResourceOutcome.Applied, "Same-slot cleanup setup failed.");
            var pending = slot.Begin("pending", null);
            var cancelBlocked = false;
            using var registration = pending.Cancellation.Register(() => { try { instance.GetState("reentry"); } catch (InvalidOperationException) { cancelBlocked = true; } throw new InvalidOperationException("cancel callback failed"); });
            var before = new RenderSink(); instance.SubmitFrame(before);
            var nextDocument = profile.CreateDocument(); nextDocument.root.id += "-next";
            var failed = false;
            try { if (dispose) instance.Dispose(); else instance.TryReplace(nextDocument, out _); }
            catch (AggregateException error)
            {
                var causes = error.Flatten().InnerExceptions;
                failed = causes.Any(e => e.Message.Contains("cancel callback failed")) && causes.Any(e => e.Message.Contains("lease callback failed"));
            }
            Require(failed && cancelBlocked && releaseBlocked && pending.Cancellation.IsCancellationRequested && lease.Releases == 1, "Same-slot cleanup lost a callback failure.");
            if (!dispose)
            {
                var after = new RenderSink(); instance.SubmitFrame(after);
                Require(before.Commands.Length > 0 && after.Commands.Length > 0 && before.Commands[0].NodeId == after.Commands[0].NodeId, "Failed cleanup committed the replacement.");
            }
            instance.Dispose();
        }
    }
    private static int VerifyResourceFixture(BackendProfile profile, string fixtureDirectory)
    {
        using var fixture = Fixture(fixtureDirectory, "backend-resource-lifecycle.json");
        var count = 0;
        foreach (var item in fixture.RootElement.EnumerateArray())
        {
            try
            {
            using var instance = Create(profile, new[] { BackendCapabilities.Resource });
            var slot = ((IBackendResources)instance).ResourcesFor("fixture");
            var tickets = new Dictionary<string, IBackendResourceTicket>(StringComparer.Ordinal);
            var leases = new Dictionary<string, Lease>(StringComparer.Ordinal);
            foreach (var step in item.GetProperty("steps").EnumerateArray())
            {
                var operation = step.GetProperty("op").GetString();
                var ticketName = step.GetProperty("ticket").GetString();
                BackendResourceCompletion result = null;
                switch (operation)
                {
                    case "begin":
                        var resourceId = step.GetProperty("resource").GetString();
                        tickets.Add(ticketName, slot.Begin(resourceId, null));
                        Require(tickets[ticketName].Id == resourceId && !tickets[ticketName].Cancellation.IsCancellationRequested, "Resource fixture begin differs: " + Id(item));
                        break;
                    case "success":
                        var leaseName = step.GetProperty("lease").GetString();
                        if (!leases.TryGetValue(leaseName, out var lease)) { lease = new Lease(); leases.Add(leaseName, lease); }
                        result = slot.CompleteSuccess(tickets[ticketName], lease);
                        Require(lease.Releases == step.GetProperty("releases").GetInt32(), "Resource fixture release differs: " + Id(item));
                        if (result.Outcome == BackendResourceOutcome.Applied) Require(ReferenceEquals(slot.Current, lease) && slot.CurrentId == tickets[ticketName].Id, "Resource fixture current differs: " + Id(item));
                        break;
                    case "failure":
                        result = slot.CompleteFailure(tickets[ticketName], step.GetProperty("cause").GetString());
                        break;
                    case "cancel":
                        result = slot.Cancel();
                        Require(tickets[ticketName].Cancellation.IsCancellationRequested, "Resource fixture cancellation differs: " + Id(item));
                        break;
                    case "replace":
                        Require(instance.TryReplace(profile.CreateDocument(), out var error) && error == null && tickets[ticketName].Cancellation.IsCancellationRequested && leases[step.GetProperty("lease").GetString()].Releases == step.GetProperty("releases").GetInt32(), "Resource fixture replacement differs: " + Id(item));
                        break;
                    case "dispose":
                        instance.Dispose();
                        Require(tickets[ticketName].Cancellation.IsCancellationRequested, "Resource fixture disposal differs: " + Id(item));
                        break;
                    default: throw new InvalidDataException("Unknown resource fixture operation: " + operation);
                }
                if (result != null)
                {
                    Require(Enum.TryParse<BackendResourceOutcome>(step.GetProperty("expected").GetString(), out var expected) && result.Outcome == expected, "Resource fixture outcome differs: " + Id(item));
                    if (step.TryGetProperty("code", out var code)) Require(result.Diagnostic != null && result.Diagnostic.Code == code.GetString(), "Resource fixture diagnostic differs: " + Id(item));
                    else Require(result.Diagnostic == null, "Resource fixture unexpected diagnostic: " + Id(item));
                }
            }
            count++;
            }
            catch (Exception caseError) when (caseError is not OutOfMemoryException) { AttachCase(caseError, CaseId("resource", item)); throw; }
        }
        return count;
    }
    private static void VerifyResourceLifecycle(BackendProfile profile, TimeSpan timeout)
    {
        var ok = profile.Backend.TryCreate(profile.CreateDocument(), new[] { BackendCapabilities.Resource }, out var instance, out var diagnostic);
        var threadTimedOut = false;
        try
        {
            Require(ok && instance is IBackendResources && diagnostic == null, "Declared resource capability unavailable.");
            var resources = (IBackendResources)instance;
            var slot = resources.ResourcesFor("image");
            var other = resources.ResourcesFor("other");
            var alias = resources.ResourcesFor("image");
            Require(slot != null && other != null && alias != null, "Resource slot is absent.");
            var ticket = slot.Begin("first", null);
            var otherTicket = other.Begin("second", null);
            var active = new Lease();
            Require(slot.CompleteSuccess(ticket, active).Outcome == BackendResourceOutcome.Applied && ReferenceEquals(slot.Current, active) && slot.CurrentId == "first" && ReferenceEquals(alias.Current, active) && alias.CurrentId == "first", "Resource application differs.");
            Require(slot.CompleteSuccess(ticket, active).Outcome == BackendResourceOutcome.Ignored && active.Releases == 0, "Duplicate active lease was released.");
            var secondTicket = slot.Begin("same-generation", null);
            var secondLease = new Lease();
            Require(slot.CompleteSuccess(secondTicket, secondLease).Outcome == BackendResourceOutcome.Applied && active.Releases == 1 && secondLease.Releases == 0 && ReferenceEquals(slot.Current, secondLease) && slot.CurrentId == "same-generation", "Active resource replacement did not release previous lease.");
            active = secondLease;
            var pending = alias.Begin("pending", null);
            Require(!otherTicket.Cancellation.IsCancellationRequested, "Resource slots are not independent.");
            var foreign = new Lease();
            foreach (var invalid in new IBackendResourceTicket[] { null, new ForgedResourceTicket(), pending })
            {
                var rejected = false;
                try { other.CompleteSuccess(invalid, foreign); } catch (ArgumentException) { rejected = true; }
                Require(rejected && foreign.Releases == 0, "Invalid resource ticket transferred ownership.");
            }
            using (var separateInstance = Create(profile, new[] { BackendCapabilities.Resource }))
            {
                var separateSlot = ((IBackendResources)separateInstance).ResourcesFor("separate");
                var separateTicket = separateSlot.Begin("separate", null);
                var rejected = false;
                try { slot.CompleteSuccess(separateTicket, foreign); } catch (ArgumentException) { rejected = true; }
                Require(rejected && foreign.Releases == 0, "Cross-instance resource ticket transferred ownership.");
            }
            var otherLease = new Lease();
            Require(other.CompleteSuccess(otherTicket, otherLease).Outcome == BackendResourceOutcome.Applied, "Independent resource slot failed.");
            Require(!instance.TryReplace(null, out diagnostic) && diagnostic != null && diagnostic.Code == "invalid-document" && !pending.Cancellation.IsCancellationRequested && ReferenceEquals(slot.Current, active), "Rejected replacement changed resources.");
            Require(instance.TryReplace(profile.CreateDocument(), out diagnostic) && diagnostic == null && pending.Cancellation.IsCancellationRequested && active.Releases == 1 && otherLease.Releases == 1, "Replacement did not invalidate resources.");
            var late = new Lease();
            Require(slot.CompleteSuccess(pending, late).Outcome == BackendResourceOutcome.Ignored && late.Releases == 1 && slot.CompleteSuccess(pending, late).Outcome == BackendResourceOutcome.Ignored && late.Releases == 1, "Late resource release differs.");
            Require(slot.CompleteFailure(pending, "late").Outcome == BackendResourceOutcome.Ignored && slot.CompleteCancelled(pending).Outcome == BackendResourceOutcome.Ignored, "Stale resource completion was not ignored.");
            var reusedTicket = slot.Begin("reused", null);
            var reusedRejected = false;
            try { slot.CompleteSuccess(reusedTicket, late); } catch (ArgumentException) { reusedRejected = true; }
            Require(reusedRejected && late.Releases == 1, "Released resource lease was accepted.");
            Require(slot.Cancel().Outcome == BackendResourceOutcome.Rejected, "Rejected resource lease changed the pending request.");
            var cancelled = slot.Begin("cancel", null);
            var cancellation = slot.Cancel();
            Require(cancellation.Outcome == BackendResourceOutcome.Rejected && cancellation.Diagnostic != null && cancellation.Diagnostic.Code == "resource-cancelled" && cancelled.Cancellation.IsCancellationRequested, "Resource cancellation differs.");
            var cancelledByHost = slot.Begin("cancelled-by-host", null);
            var cancellationResult = slot.CompleteCancelled(cancelledByHost);
            Require(cancellationResult.Outcome == BackendResourceOutcome.Rejected && cancellationResult.Diagnostic != null && cancellationResult.Diagnostic.Code == "resource-cancelled" && cancelledByHost.Cancellation.IsCancellationRequested, "Host resource cancellation differs.");
            var failing = slot.Begin("missing", null);
            var failure = slot.CompleteFailure(failing, "missing cause");
            Require(failure.Outcome == BackendResourceOutcome.Rejected && failure.Diagnostic != null && failure.Diagnostic.Code == "resource-failed" && failure.Diagnostic.Severity == "error" && failure.Diagnostic.Field == "resource" && failure.Diagnostic.Cause == "missing cause", "Resource failure differs.");
            var ownerTicket = slot.Begin("owner", null);
            var ownerLease = new Lease();
            var rejectedThread = false;
            Exception threadError = null;
            var thread = new System.Threading.Thread(() => { try { slot.CompleteSuccess(ownerTicket, ownerLease); } catch (InvalidOperationException) { rejectedThread = true; } catch (Exception error) { threadError = error; } }) { IsBackground = true };
            thread.Start();
            if (!thread.Join(timeout)) { threadTimedOut = true; throw Failure("thread-timeout", "resource:wrong-thread", "Resource completion timed out; active instance was not disposed."); }
            if (threadError != null) throw Failure("thread-exception", "resource:wrong-thread", "Resource completion raised an unexpected exception.", threadError);
            Require(rejectedThread && ownerLease.Releases == 0 && slot.CompleteSuccess(ownerTicket, ownerLease).Outcome == BackendResourceOutcome.Applied, "Wrong-thread resource completion transferred ownership.");
            var afterDispose = slot.Begin("after-dispose", null);
            instance.Dispose();
            Require(afterDispose.Cancellation.IsCancellationRequested && ownerLease.Releases == 1, "Resource disposal did not cancel or release.");
            var lateAfterDispose = new Lease();
            Require(slot.CompleteSuccess(afterDispose, lateAfterDispose).Outcome == BackendResourceOutcome.Ignored && lateAfterDispose.Releases == 1 && slot.CompleteFailure(afterDispose, "late").Outcome == BackendResourceOutcome.Ignored && slot.CompleteCancelled(afterDispose).Outcome == BackendResourceOutcome.Ignored, "Late completion after disposal differs.");
            var disposedRejected = false;
            try { slot.Begin("invalid", null); } catch (ObjectDisposedException) { disposedRejected = true; }
            Require(disposedRejected, "Disposed slot accepted a request.");
            disposedRejected = false;
            try { _ = slot.Current; } catch (ObjectDisposedException) { disposedRejected = true; }
            Require(disposedRejected, "Disposed slot allowed current access.");
        }
        finally { if (!threadTimedOut) instance?.Dispose(); }
        var version = new BackendCapability(BackendCapabilities.Resource.Name, 2);
        ok = profile.Backend.TryCreate(profile.CreateDocument(), new[] { version }, out var rejectedInstance, out diagnostic);
        try { Require(!ok && rejectedInstance == null && diagnostic != null && diagnostic.Code == "unsupported-capability-version" && diagnostic.Field == "capability", "Resource capability version rejection differs."); }
        finally { rejectedInstance?.Dispose(); }
    }
    private sealed class ForgedTextToken : IBackendPreparedText { }
    private static void VerifyTextFailures(BackendProfile profile, string fixtureDirectory)
    {
        using var instance = Create(profile, new[] { BackendCapabilities.Text });
        var service = (IBackendText)instance;
        var policy = BackendTextPolicy.Create("primary", 1.5, 40);
        var host = new TextHost("primary", "missing", "fallback") { PrimaryOverride = BackendFontStatus.Pending };
        var session = service.CreateTextSession(host, policy, "fallback");
        Require(!session.TryPrepare("pending", out var prepared, out var error) && prepared == null && error != null && error.Code == "font-pending" && error.Severity == "warning" && error.Field == "font" && error.Cause == "primary" && host.Measured == 0, "Text pending diagnostic differs.");
        host.PrimaryOverride = BackendFontStatus.Failed;
        var noFallback = service.CreateTextSession(host, policy, null);
        Require(!noFallback.TryPrepare("failed", out prepared, out error) && prepared == null && error != null && error.Code == "font-failed" && error.Severity == "error" && error.Field == "font" && error.Cause == "missing" && host.Measured == 0, "Text failure diagnostic differs.");
        host.FallbackStatus = BackendFontStatus.Failed;
        Require(!session.TryPrepare("failed", out prepared, out error) && prepared == null && error != null && error.Code == "font-failed" && error.Field == "font" && error.Cause == "fallback-missing" && host.Measured == 0, "Fallback font failure differs.");
        host.ThrowAt = "status";
        Require(!session.TryPrepare("status", out prepared, out error) && prepared == null && error != null && error.Code == "font-status-failed" && error.Field == "font" && error.Cause != null && error.Cause.Contains("status failed") && host.Measured == 0, "Text status exception differs.");
        host.ThrowAt = "measure"; host.PrimaryReady = true; host.PrimaryOverride = null;
        Require(!session.TryPrepare("measure", out prepared, out error) && prepared == null && error != null && error.Code == "text-measure-failed" && error.Field == "text" && error.Cause != null && error.Cause.Contains("measure failed"), "Text measure exception differs.");
        host.ThrowAt = null; host.InvalidMetrics = true;
        Require(!session.TryPrepare("metrics", out prepared, out error) && prepared == null && error != null && error.Code == "invalid-text-metrics" && error.Field == "text", "Invalid text metrics were accepted.");
        host.InvalidMetrics = false;
        using (var widths = Fixture(fixtureDirectory, "backend-text-width.json"))
        {
            var widthText = widths.RootElement.GetProperty("text").GetString();
            var widthScale = widths.RootElement.GetProperty("scale").GetDouble();
            foreach (var item in widths.RootElement.GetProperty("cases").EnumerateArray())
            {
                var maximum = item.GetProperty("wrapWidth").GetDouble();
                var expectedWidth = item.GetProperty("expectedWidth").GetDouble();
                var bounded = service.CreateTextSession(host, BackendTextPolicy.Create("primary", widthScale, maximum), null);
                Require(bounded.TryPrepare(widthText, out var boundedToken, out error) && error == null && host.MeasuredPolicy.Scale == widthScale && host.MeasuredPolicy.WrapWidth == maximum && host.MeasuredSize.Width == expectedWidth && bounded.TryDraw(boundedToken, out error) && error == null && host.DrawnPolicy.WrapWidth == maximum && host.DrawnSize.Width == expectedWidth, "Text width bound differs: " + Id(item));
            }
        }
        Require(session.TryPrepare("valid", out prepared, out error) && prepared != null && error == null, "Valid text preparation failed.");
        host.ThrowAt = "draw";
        Require(!session.TryDraw(prepared, out error) && error != null && error.Code == "text-draw-failed" && error.Field == "text" && error.Cause != null && error.Cause.Contains("draw failed"), "Text draw exception differs.");
        host.ThrowAt = null;
        foreach (var invalid in new IBackendPreparedText[] { null, new ForgedTextToken() })
        {
            var rejected = false;
            try { session.TryDraw(invalid, out _); } catch (ArgumentException) { rejected = true; }
            Require(rejected, "Invalid text token was accepted.");
        }
        using (var otherInstance = Create(profile, new[] { BackendCapabilities.Text }))
        {
            var otherSession = ((IBackendText)otherInstance).CreateTextSession(host, policy, null);
            var rejected = false;
            try { otherSession.TryDraw(prepared, out _); } catch (ArgumentException) { rejected = true; }
            Require(rejected, "Cross-instance text token was accepted.");
        }
        Require(instance.TryReplace(profile.CreateDocument(), out error) && error == null, "Text replacement failed.");
        var stalePrepareRejected = false;
        try { session.TryPrepare("stale", out _, out _); } catch (InvalidOperationException staleError) when (staleError is not ObjectDisposedException) { stalePrepareRejected = true; }
        Require(stalePrepareRejected, "Stale text preparation was accepted.");
        var staleDrawRejected = false;
        try { session.TryDraw(prepared, out _); } catch (InvalidOperationException staleError) when (staleError is not ObjectDisposedException) { staleDrawRejected = true; }
        Require(staleDrawRejected, "Stale text token was accepted.");
    }
    private static bool ContainsRenderField(Document document, string field)
    {
        var node = document.root;
        var style = node.style;
        return field switch
        {
            "style" => style != null,
            "style.background" => style?.background != null,
            "style.image" => style?.image != null,
            "style.imageTint" => style?.imageTint != null,
            "style.imageSlice" => style?.imageSlice != null,
            "style.color" => style?.color != null,
            "style.clip" => style != null && style.clip,
            "style.fontSize" => style != null && style.fontSize.HasValue,
            "style.textAlign" => style?.textAlign != null,
            "style.verticalAlign" => style?.verticalAlign != null,
            "bind" => node.bind != null,
            "events" => node.events != null,
            "text" => node.text != null,
            "icon" => node.icon != null,
            _ => false,
        };
    }
    private static Document RenderDocument(JsonElement item)
    {
        string background = item.GetProperty("background").GetString(), image = item.GetProperty("image").GetString(), tint = item.GetProperty("tint").GetString(), color = item.GetProperty("color").GetString();
        var sliceValue = item.GetProperty("slice");
        double[] slice = null;
        if (sliceValue.ValueKind != JsonValueKind.Null) { var values = new List<double>(); foreach (var value in sliceValue.EnumerateArray()) values.Add(value.GetDouble()); slice = values.ToArray(); }
        bool hasExtra = item.TryGetProperty("extra", out var extra);
        bool clip = hasExtra && extra.TryGetProperty("clip", out var clipValue) && clipValue.GetBoolean();
        double? size = hasExtra && extra.TryGetProperty("fontSize", out var sizeValue) ? sizeValue.GetDouble() : null;
        string horizontal = hasExtra && extra.TryGetProperty("textAlign", out var h) ? h.GetString() : null;
        string vertical = hasExtra && extra.TryGetProperty("verticalAlign", out var v) ? v.GetString() : null;
        string binding = hasExtra && extra.TryGetProperty("bind", out var b) ? b.GetString() : null;
        string action = hasExtra && extra.TryGetProperty("event", out var e) ? e.GetString() : null;
        string text = hasExtra && extra.TryGetProperty("text", out var t) ? t.GetString() : null;
        string icon = hasExtra && extra.TryGetProperty("icon", out var i) ? i.GetString() : null;
        var style = background == null && image == null && tint == null && color == null && slice == null && !clip && !size.HasValue && horizontal == null && vertical == null ? null : new Style { background = background, image = image, imageTint = tint, color = color, imageSlice = slice, clip = clip, fontSize = size, textAlign = horizontal, verticalAlign = vertical };
        var node = new Node { id = "root", kind = "panel", layout = new Layout { x = 0, y = 0, width = 100, height = 80 }, children = FSharpList<Node>.Empty, style = style, bind = binding == null ? null : new Binding { text = binding }, events = action == null ? null : new Events { click = action }, text = text, icon = icon };
        return new Document { version = 1, name = "render", viewport = new Viewport { width = 100, height = 80 }, root = node };
    }
}
