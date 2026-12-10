namespace FSharpConsumer

open Morph.Core.Backend

module Consumer =
    // GH-46 AC-11: instantiate the reference adapter from a package consumer.
    let createMemoryBackend () : IBackend = InMemoryBackend() :> IBackend

    let observe (backend: IBackend) (document: Morph.Core.Document) =
        let mutable instance = Unchecked.defaultof<IBackendInstance>
        let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
        if not (backend.TryCreate(document, [| BackendCapabilities.Render |], &instance, &diagnostic)) then failwith diagnostic.Code
        use instance = instance
        instance.SetState("score", "11")
        if instance.TryReplace(Unchecked.defaultof<Morph.Core.Document>, &diagnostic) then failwith "Invalid document was accepted."
        if diagnostic.Code <> "invalid-document" then failwith "Diagnostic was lost."
        instance.GetState("score")

    // GH-46 AC-16: consume optional diagnostics from an independently implemented backend.
    let observeDiagnostics (backend: IBackend) (document: Morph.Core.Document) =
        match backend with
        | :? IBackendWithDiagnostics as diagnosticBackend ->
            let mutable seen = Unchecked.defaultof<BackendDiagnostic>
            let sink = { new IBackendDiagnosticSink with member _.Emit(value) = seen <- value }
            let mutable instance = Unchecked.defaultof<IBackendInstance>
            let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
            if not (diagnosticBackend.TryCreateWithDiagnostics(document, [||], sink, &instance, &diagnostic)) then failwith diagnostic.Code
            use instance = instance
            if instance.TryReplace(Unchecked.defaultof<Morph.Core.Document>, &diagnostic) then failwith "Invalid replacement was accepted."
            if isNull (box seen) || seen.Code <> diagnostic.Code then failwith "Sink did not observe failure."
            seen.Code
        | _ -> failwith "Diagnostic capability is unavailable."

    // GH-46 AC-4: consume the independently implemented input capability.
    let observeInput (backend: IBackend) (document: Morph.Core.Document) =
        let mutable instance = Unchecked.defaultof<IBackendInstance>
        let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
        if not (backend.TryCreate(document, [| BackendCapabilities.Pointer; BackendCapabilities.KeyboardActivate |], &instance, &diagnostic)) then failwith diagnostic.Code
        use instance = instance
        match instance with
        | :? IBackendInput as input ->
            let actions = [| BackendInput.PointerClick(1., 1.); BackendInput.KeyDown("Enter") |]
            let events = Array.zeroCreate<BackendEvent> 2
            let mutable count = 0
            if not (input.TryDispatch(System.ReadOnlySpan<BackendInput>(actions), System.Span<BackendEvent>(events), &count, &diagnostic)) || count <> 2 || input.FocusedId <> "button" then failwith "Input failed."
            events[0].Event + "," + events[1].Event
        | _ -> failwith "Input capability was not provided."

    // GH-46 AC-12: the same factories are consumable from F#.
    let observeRenderValues () =
        let slice = BackendImageSlice.Create(1., 2., 3., 4.)
        let image = BackendRenderImage.Create("sprite.png", "#ffffff80", System.Nullable slice)
        let text = BackendRenderText.Create("caption", null, "#11223340", System.Nullable 12., "center", "middle")
        let command = BackendRenderCommand.Create("node", "panel", BackendRect.Create(1., 2., 30., 40.), BackendRect.Create(0., 0., 20., 20.), true, "#aabbcc80", image, text)
        command.Bounds.X = 1. && command.Clip.Width = 20. && command.Image.Slice.Value.Bottom = 4. && command.Text.Color = "#11223340" && command.Background = "#aabbcc80"

    // GH-46 AC-5: use the candidate text service from F#.
    let observeText (backend: IBackend) (document: Morph.Core.Document) =
        let mutable instance = Unchecked.defaultof<IBackendInstance>
        let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
        if not (backend.TryCreate(document, [| BackendCapabilities.Text |], &instance, &diagnostic)) then failwith diagnostic.Code
        use instance = instance
        let mutable draws = 0
        let host =
            { new IBackendTextHost with
                member _.FontStatus(_, cause) = cause <- null; BackendFontStatus.Ready
                member _.Measure(policy, text) = BackendTextSize(float text.Length * policy.Scale, policy.WrapWidth)
                member _.Draw(policy, text, size) =
                    if policy.FontId = "ui" && text = "hello" && size.Width = 10. && size.Height = 40. then draws <- draws + 1 }
        let session = (instance :?> IBackendText).CreateTextSession(host, BackendTextPolicy.Create("ui", 2., 40.), null)
        let mutable prepared = Unchecked.defaultof<IBackendPreparedText>
        session.TryPrepare("hello", &prepared, &diagnostic) && session.TryDraw(prepared, &diagnostic) && draws = 1

    // GH-46 AC-6: consume a resource slot and ownership from F#.
    let observeResource (backend: IBackend) (document: Morph.Core.Document) =
        let mutable instance = Unchecked.defaultof<IBackendInstance>
        let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
        if not (backend.TryCreate(document, [| BackendCapabilities.Resource |], &instance, &diagnostic)) then failwith diagnostic.Code
        use instance = instance
        let mutable releases = 0
        let lease = { new System.IDisposable with member _.Dispose() = releases <- releases + 1 }
        let slot = (instance :?> IBackendResources).ResourcesFor("portrait")
        let ticket = slot.Begin("portrait-id", null)
        let applied = slot.CompleteSuccess(ticket, lease)
        let current = applied.Outcome = BackendResourceOutcome.Applied && obj.ReferenceEquals(slot.Current, lease) && slot.CurrentId = "portrait-id"
        instance.Dispose()
        current && releases = 1
