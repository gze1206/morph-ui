using System;
using Microsoft.FSharp.Collections;
using Morph.Core;
using Morph.Core.Backend;

var doc = new Document {
    version = 1, name = "external", viewport = new Viewport { width = 100, height = 50 },
    root = new Node { id = "root", kind = "panel", layout = new Layout { x = 0, y = 0, width = 100, height = 50 }, children = FSharpList<Node>.Empty }
};
IBackend backend = new ExternalBackend.Backend();
if (CSharpConsumer.Consumer.Observe(backend, doc) != "7") throw new InvalidOperationException("C# consumer failed.");
if (FSharpConsumer.Consumer.observe(backend, doc) != "11") throw new InvalidOperationException("F# consumer failed.");
if (backend.TryCreate(doc, new[] { BackendCapabilities.Pointer }, out _, out var diagnostic) || diagnostic.Field != "capability") throw new InvalidOperationException("Required capability was not rejected.");
if (!backend.TryCreate(doc, new[] { BackendCapabilities.Render }, out var instance, out diagnostic)) throw new InvalidOperationException("Creation failed.");
if (instance.TryClickAt(1, 1, out _, out diagnostic) || diagnostic.Field != "pointer") throw new InvalidOperationException("Unsupported input was not diagnosed.");
instance.Dispose();
instance.Dispose();
try { instance.GetState("score"); throw new InvalidOperationException("Disposed instance accepted a call."); } catch (ObjectDisposedException) { }
Console.WriteLine("External C# backend and F#/C# consumers passed.");
