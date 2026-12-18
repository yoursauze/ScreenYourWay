namespace JungleScreen;

internal sealed partial class JungleController
{
    private StudioDocument document;
    private bool gameDetected;
    private sealed record Projection(StudioDocument Document, uint Mask, string Mode,
        StudioLayout Layout, StudioTrigger[] Active, StudioTrigger[] Actions, string? ForcedMode);
    private Projection? projection;
    private string? demoProcess;
    internal string? DemoProcess => Volatile.Read(ref demoProcess);
    internal void SimulateProcess(string? name)
    {
        if (!IsDemo) throw new InvalidOperationException("Проверка доступна только в демо.");
        Volatile.Write(ref demoProcess, name);
    }

    // The projected layout is transient. Persist and edit only the base document.
    private Projection? View(StudioDocument doc)
    {
        var state = Volatile.Read(ref projection);
        return ReferenceEquals(state?.Document, doc) ? state : null;
    }
    internal StudioTrigger[] ActiveTriggers => View(Document)?.Active ?? [];
    internal StudioTrigger[] ActiveActions => View(Document)?.Actions ?? [];
    internal bool IsDemo { get; }
    internal event Action? DocumentChanged;
    internal StudioDocument Document => Volatile.Read(ref document);
    internal string ActiveMode => ModeOf(Document);
    internal StudioLayout Layout
    {
        get
        {
            var current = Document;
            return View(current)?.Layout ?? current.For(DefaultMode(current));
        }
    }

    private string ModeOf(StudioDocument current) => View(current)?.Mode ?? DefaultMode(current);
    private string DefaultMode(StudioDocument current) => current.Mode == "auto"
        ? (Volatile.Read(ref gameDetected) ? "game" : "work")
        : current.Mode;

    // One writer, the renderer. Reuse an unchanged projection so that the panel can
    // reject a stale frame by identity even when a rule adds a temporary widget.
    internal StudioLayout EvaluateTriggers(StudioDocument doc, JungleReading cpu, bool game, bool music,
        int minute, IReadOnlySet<string> processes)
    {
        var last = Volatile.Read(ref projection);
        if (doc.Triggers.Length == 0)
        {
            if (last != null) Volatile.Write(ref projection, null);
            UpdateGame(game);
            return doc.For(DefaultMode(doc));
        }
        Volatile.Write(ref gameDetected, game);
        uint mask = 0;
        for (int i = 0; i < doc.Triggers.Length; i++)
        {
            var rule = doc.Triggers[i];
            if (!TriggerRules.Matches(rule, cpu, game, music, minute, processes)) continue;
            mask |= 1u << i;
        }
        if (last != null && ReferenceEquals(last.Document, doc) && last.Mask == mask &&
            last.Mode == (last.ForcedMode ?? DefaultMode(doc)))
            return last.Layout;
        return Project(doc, mask);
    }

    private StudioLayout Project(StudioDocument doc, uint mask)
    {
        var active = doc.Triggers.Where((_, i) => (mask & 1u << i) != 0).ToArray();
        var actions = TriggerRules.ActionsFor(active);
        var forcedMode = Array.Find(actions, a => a.Action == "mode")?.Target;
        string mode = forcedMode ?? DefaultMode(doc);
        var layout = TriggerRules.ApplyActions(doc.For(mode), actions);
        lock (stateGate)
        {
            if (!ReferenceEquals(document, doc)) return layout;
            Volatile.Write(ref projection, new Projection(doc, mask, mode, layout, active, actions, forcedMode));
        }
        DocumentChanged?.Invoke();
        return layout;
    }

    internal void UpdateGame(bool detected)
    {
        if (Volatile.Read(ref gameDetected) == detected) return;
        Volatile.Write(ref gameDetected, detected);
        if (Document.Mode == "auto") DocumentChanged?.Invoke();
    }

    internal System.Windows.FrameworkElement CreateEditor() => new StudioEditor(this);

    internal bool TryApply(StudioDocument next, long expectedRevision, bool validateOnly, out string? error)
    {
        error = StudioCatalog.Validate(next);
        if (error != null) return false;
        lock (stateGate)
        {
            if (shutdown != null)
            {
                error = "Приложение закрывается.";
                return false;
            }
            if (expectedRevision != document.Revision || next.Revision != expectedRevision)
            {
                error = "Раскладка изменилась. Получите актуальную версию.";
                return false;
            }
            if (validateOnly || document == next) return true;
            var committed = next with { Revision = expectedRevision + 1 };
            if (!ReferenceEquals(document.Triggers, next.Triggers) && DemoProcess is { } demo &&
                !next.Triggers.Any(t => t.Enabled && t.Event == "app" &&
                    string.Equals(demo, TriggerRules.ProcessKey(t.ProcessName), StringComparison.OrdinalIgnoreCase)))
                Volatile.Write(ref demoProcess, null);
            // A widget edit must not switch to the fallback mode for a frame.
            if (View(document) is { } view && ReferenceEquals(document.Triggers, next.Triggers))
            {
                var mode = view.ForcedMode ?? DefaultMode(committed);
                var projected = TriggerRules.ApplyActions(committed.For(mode), view.Actions);
                Volatile.Write(ref projection, view with { Document = committed, Mode = mode, Layout = projected });
            }
            Volatile.Write(ref document, committed);
            saveTimer?.Change(350, Timeout.Infinite);
        }
        DocumentChanged?.Invoke();
        return true;
    }

    internal bool EditLayout(Func<StudioLayout, StudioLayout> edit)
    {
        var current = Document;
        string mode = ModeOf(current);
        return TryApply(current.WithLayout(mode, edit(current.For(mode))), current.Revision, false, out _);
    }

    internal void SetMode(string mode)
    {
        var current = Document;
        TryApply(current with { Mode = mode }, current.Revision, false, out _);
    }
}
