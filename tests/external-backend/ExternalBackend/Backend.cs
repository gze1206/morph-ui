using System;
using Morph.Core;
using Morph.Core.Backend;

namespace ExternalBackend;

public sealed class Backend : IBackend
{
    public bool TryCreate(Document document, string[] required, out IBackendInstance instance, out BackendDiagnostic diagnostic)
    {
        instance = null;
        diagnostic = new BackendDiagnostic("unsupported-document", "error", null, "document", "Example backend does not render documents.");
        return false;
    }
}
