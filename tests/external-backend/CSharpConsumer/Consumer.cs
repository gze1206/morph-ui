using System;
using Morph.Core.Backend;

namespace CSharpConsumer;

public static class Consumer
{
    public static string Observe(IBackend backend)
    {
        backend.TryCreate(null, Array.Empty<string>(), out _, out var diagnostic);
        return diagnostic.Code;
    }
}
