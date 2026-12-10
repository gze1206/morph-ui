using System;
using Morph.Core;
using Morph.Core.Backend;

namespace CSharpConsumer {
public static class Consumer
{
    private sealed class Sink : IBackendRenderSink
    {
        public int Count;
        public void Submit(ReadOnlySpan<BackendRenderCommand> commands) { Count += commands.Length; }
    }
    public static string Observe(IBackend backend, Document document)
    {
        if (!backend.TryCreate(document, new[] { BackendCapabilities.Render }, out var instance, out var diagnostic)) throw new InvalidOperationException(diagnostic.Code);
        using (instance)
        {
            instance.SetState("score", "7");
            var sink = new Sink();
            instance.SubmitFrame(sink);
            if (sink.Count != 1 || instance.TryReplace(null, out diagnostic) || diagnostic.Code != "invalid-document") throw new InvalidOperationException("Contract observation failed.");
            return instance.GetState("score");
        }
    }
}
}
