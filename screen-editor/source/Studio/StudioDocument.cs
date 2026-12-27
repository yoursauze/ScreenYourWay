namespace JungleScreen;

internal sealed record StudioWidget(string Id, string Kind, int X, int Y, int Width, int Height,
    string? Text = null, string? Signal = null, string? Format = null,
    int Opacity = 100, bool ShowCover = true);

internal sealed record StudioBinding(string Source, double Min, double Max, bool Invert = false)
{
    internal double Map(double input)
    {
        var t = Math.Clamp((input - Min) / (Max - Min), 0, 1);
        return Invert ? 1 - t : t;
    }
}

internal sealed record StudioLayout
{
    public StudioWidget[] Widgets { get; init; } = [];
    public Dictionary<string, double> Values { get; init; } = new();
    public Dictionary<string, StudioBinding> Bindings { get; init; } = new();

    internal double Value(string key, double fallback) => Values.GetValueOrDefault(key, fallback);

    internal StudioLayout WithValue(string key, double value) =>
        this with { Values = new(Values) { [key] = value } };

    internal StudioLayout WithBinding(string key, StudioBinding? binding)
    {
        var next = new Dictionary<string, StudioBinding>(Bindings);
        if (binding is null) next.Remove(key);
        else next[key] = binding;
        return this with { Bindings = next };
    }

    internal static StudioLayout Default(string mode) => new()
    {
        Widgets = mode switch
        {
            "work" => [
                new("cpu", "cpu", 579, 182, 234, 150),
                new("clock", "clock", 24, 20, 184, 76),
                new("load", "load", 24, 402, 174, 48)
            ],
            "game" => [
                new("fps", "fps", 24, 24, 315, 92),
                new("cpu", "cpu", 579, 182, 234, 150),
                new("load", "load", 24, 402, 174, 48)
            ],
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        }
    };

    // Opening the real profile must not request media session access until the user adds Music.
    internal static StudioLayout DemoWork()
    {
        var work = Default("work");
        return work with
        {
            Widgets = [..work.Widgets.Where(w => w.Kind != "load"), new("music", "music", 36, 336, 368, 116)]
        };
    }

    internal StudioLayout Resolve(JungleReading reading)
    {
        if (Bindings.Count == 0) return this;
        Dictionary<string, double>? result = null;
        foreach (var (key, b) in Bindings)
        {
            if (StudioCatalog.Signal(b.Source, reading) is not double input) continue;
            (result ??= new(Values))[key] = b.Map(input);
        }
        return result == null ? this : this with { Values = result };
    }
}

internal sealed record StudioTriggerAction(string Action, string Target, int Percent = 100);

// The first action is stored on the trigger. AdditionalActions holds the rest in order.
internal sealed record StudioTrigger(string Id, string Event, string Action, string Target,
    bool Enabled = true, string ProcessName = "", int Threshold = 75,
    int From = 1320, int Until = 420, int Percent = 100, StudioTriggerAction[]? AdditionalActions = null);

internal sealed record StudioDocument
{
    public StudioTrigger[] Triggers { get; init; } = [];
    public int Version { get; init; } = 1;
    public long Revision { get; init; }
    public string Mode { get; init; } = "work";
    public StudioLayout Work { get; init; } = StudioLayout.Default("work");
    public StudioLayout Game { get; init; } = StudioLayout.Default("game");

    internal StudioLayout For(string mode) => mode switch
    {
        "work" => Work,
        "game" => Game,
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    internal StudioDocument WithLayout(string mode, StudioLayout layout) => mode switch
    {
        "work" => this with { Work = layout },
        "game" => this with { Game = layout },
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };
}

internal static class StudioCatalog
{
    internal static readonly string[] Kinds = ["cpu", "freq", "load", "weather", "music", "fps", "clock", "text"];
    internal static readonly string[] Keys = ["water", "foliage", "pulses", "heat", "frost", "lighting",
        "background", "front", "waterLevel", "waterActivity", "waves", "refraction", "caustics", "bubbles", "spray", "foam",
        "waveDirect", "waveReflected", "waveCrossSea", "waveChop", "sway",
        "leaf01", "leaf02", "leaf03", "leaf04", "leaf05", "leaf06", "leaf07", "leaf08", "leaf09", "leaf10", "leaf11", "leaf12",
        "pulseCore", "pulseHalo", "emission", "lamp", "shimmer", "spark", "beetle", "dew",
        "precipitation", "wind", "fog", "wetness", "lightning", "daylight", "weatherEffects"];
    internal static readonly string[] Signals = ["cpu.temp", "cpu.load", "cpu.freq"];

    internal static double? Signal(string? key, JungleReading r)
    {
        float? result = key switch
        {
            "cpu.temp" => r.Celsius,
            "cpu.freq" when r.FrequencyMhz > 0 => r.FrequencyMhz / 1000f,
            "cpu.load" when r.LoadPercent is >= 0 and <= 100 => r.LoadPercent,
            _ => null
        };
        return result is float n && float.IsFinite(n) ? n : null;
    }

    internal static (int Width, int Height) Minimum(string kind) => kind switch
    {
        "cpu" or "freq" or "load" => (128, 36),
        "weather" => (168, 52),
        "music" => (180, 60),
        "fps" => (140, 48),
        "clock" => (104, 36),
        "text" => (96, 36),
        _ => throw new ArgumentException("Неизвестный виджет.", nameof(kind))
    };

    internal static StudioWidget Create(string kind, StudioLayout layout)
    {
        (int w, int h) = kind switch
        {
            "cpu" or "freq" or "load" => (174, 48),
            "weather" => (292, 100),
            "music" => (330, 96),
            "fps" => (250, 72),
            "clock" => (160, 60),
            "text" => (220, 56),
            _ => throw new ArgumentException("Неизвестный виджет.", nameof(kind))
        };
        string id = kind;
        for (int i = 2; layout.Widgets.Any(widget => widget.Id == id); i++) id = kind + i;
        // Prefer edges and space alongside an existing tile. Keep the CPU chamber visible.
        int[] xs = [18, 942 - w, ..layout.Widgets.SelectMany(b => new[] { b.X + b.Width + 8, b.X - w - 8 })];
        int[] ys = [462 - h, 18, ..layout.Widgets.SelectMany(b => new[] { b.Y + b.Height + 8, b.Y - h - 8 })];
        var best = (x: 18, y: 18, cost: int.MaxValue);
        foreach (int x in xs.Where(n => n >= 0 && n <= 960 - w).Distinct())
        foreach (int y in ys.Where(n => n >= 0 && n <= 480 - h).Distinct())
        {
            int cost = layout.Widgets.Sum(b =>
                Math.Max(0, Math.Min(x + w + 6, b.X + b.Width + 6) - Math.Max(x, b.X)) *
                Math.Max(0, Math.Min(y + h + 6, b.Y + b.Height + 6) - Math.Max(y, b.Y)));
            if (cost < best.cost) best = (x, y, cost);
        }
        return new(id, kind, best.x, best.y, w, h, kind == "text" ? "Мой экран" : null);
    }

    internal static string? Validate(StudioDocument doc)
    {
        if (doc is null || doc.Version != 1 || doc.Revision is < 0 or >= long.MaxValue - 1)
            return "Некорректная версия раскладки.";
        if (doc.Mode is not ("work" or "game" or "auto")) return "Выберите режим.";
        return TriggerRules.Validate(doc.Triggers) ?? Check(doc.Work) ?? Check(doc.Game);
    }

    private static string? Check(StudioLayout layout)
    {
        if (layout?.Widgets is null || layout.Values is null || layout.Bindings is null)
            return "Неполная раскладка.";
        if (layout.Widgets.Length > 16) return "В режиме может быть до 16 виджетов.";
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var widget in layout.Widgets)
        {
            if (widget?.Id is not { Length: >= 1 and <= 48 } id || !ids.Add(id) ||
                id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
                return "Проверьте идентификаторы виджетов.";
            if (!Kinds.Contains(widget.Kind)) return "Неизвестный виджет.";
            if (widget.Opacity is < 10 or > 100)
                return "Непрозрачность должна быть от 10 до 100 %.";
            if (widget.Kind != "music" && !widget.ShowCover)
                return "Обложку можно менять только у музыки.";
            var (width, height) = Minimum(widget.Kind);
            if (widget.Width < width || widget.Height < height || widget.X < 0 || widget.Y < 0 ||
                widget.X > 960 - widget.Width || widget.Y > 480 - widget.Height)
                return "Проверьте размер и положение виджета.";
            if (widget.Kind == "text")
            {
                if (widget.Text is { Length: > 64 } || widget.Text?.Any(char.IsControl) == true ||
                    widget.Signal is not null && !Signals.Contains(widget.Signal) ||
                    widget.Signal is null && string.IsNullOrWhiteSpace(widget.Text) ||
                    widget.Format is not (null or "0" or "0.0" or "0.00"))
                    return "Проверьте текст, источник и числовой формат.";
            }
            else if (widget.Text != null || widget.Signal != null || widget.Format != null)
                return "Текст, сигнал и формат доступны для текстового виджета.";
        }
        foreach (var (key, value) in layout.Values)
            if (!Keys.Contains(key) || !double.IsFinite(value) || value is < 0 or > 1)
                return "Недопустимый параметр слоя.";
        foreach (var (key, b) in layout.Bindings)
            if (!Keys.Contains(key) || b == null || !Signals.Contains(b.Source) ||
                !double.IsFinite(b.Min) || !double.IsFinite(b.Max) ||
                b.Min >= b.Max || !double.IsFinite(b.Max - b.Min))
                return "Проверьте сигнал и диапазон привязки.";
        return null;
    }
}
