using System;
using Morph.Core;
using Morph.Core.Backend;

namespace CSharpConsumer {
public static class Consumer
{
    // GH-46 AC-11: instantiate the reference adapter from a package consumer.
    public static IBackend CreateMemoryBackend() => new InMemoryBackend();
    private sealed class Sink : IBackendRenderSink
    {
        public int Count;
        public void Submit(ReadOnlySpan<BackendRenderCommand> commands) { Count += commands.Length; }
    }
    // GH-46 AC-12: create immutable values from an independent C# consumer.
    public static bool ObserveRenderValues()
    {
        var slice = BackendImageSlice.Create(1, 2, 3, 4);
        var image = BackendRenderImage.Create("sprite.png", "#ffffff80", slice);
        var text = BackendRenderText.Create("caption", null, "#11223340", 12.0, "center", "middle");
        var command = BackendRenderCommand.Create("node", "panel", BackendRect.Create(1, 2, 30, 40), BackendRect.Create(0, 0, 20, 20), true, "#aabbcc80", image, text);
        return command.Bounds.X == 1 && command.Clip.Width == 20 && command.Image.Slice.Value.Bottom == 4 && command.Text.Color == "#11223340" && command.Background == "#aabbcc80";
    }
    // GH-46 AC-4: request input and use the optional caller-owned event buffer.
    public static string ObserveInput(IBackend backend, Document document)
    {
        if (!backend.TryCreate(document, new[] { BackendCapabilities.Pointer, BackendCapabilities.KeyboardActivate }, out var instance, out var diagnostic)) throw new InvalidOperationException(diagnostic.Code);
        using (instance)
        {
            if (!(instance is IBackendInput input)) throw new InvalidOperationException("Input capability was not provided.");
            var actions = new[] { BackendInput.PointerClick(1, 1), BackendInput.KeyDown("Enter") };
            var events = new BackendEvent[2];
            if (!input.TryDispatch(actions, events, out var count, out diagnostic) || count != 2 || input.FocusedId != "button") throw new InvalidOperationException(diagnostic?.Code ?? "Input failed.");
            return events[0].Event + "," + events[1].Event;
        }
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
