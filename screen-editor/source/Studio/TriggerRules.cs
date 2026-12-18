using System.Runtime.CompilerServices;

namespace JungleScreen;

internal static class TriggerRules
{
    internal const int MaxActions = 16;

    // Expanded actions retain the owning rule's ID and condition for status and priority.
    internal static IEnumerable<StudioTrigger> Expand(StudioTrigger rule)
    {
        yield return rule.AdditionalActions == null ? rule : rule with { AdditionalActions = null };
        if (rule.AdditionalActions == null) yield break;
        foreach (var action in rule.AdditionalActions)
            yield return rule with { Action = action.Action, Target = action.Target, Percent = action.Percent,
                AdditionalActions = null };
    }

    internal static StudioTrigger[] ActionsFor(StudioTrigger[] active) =>
        Array.Exists(active, rule => rule.AdditionalActions != null)
            ? active.SelectMany(Expand).ToArray() : active;

    internal static string? Validate(StudioTrigger[] rules)
    {
        if (rules == null) return "Не задан список триггеров.";
        if (rules.Length > 32) return "Можно создать до 32 триггеров.";
        if (rules.Length == 0) return null;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            if (rule?.Id is not { Length: >= 1 and <= 48 } id || !ids.Add(id) ||
                id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
                return "Проверьте идентификаторы триггеров.";
            if (rule.Event is not ("app" or "game" or "music" or "temp" or "tempBelow" or "load" or "loadBelow" or "time"))
                return "Выберите событие триггера.";
            if (rule.Event == "app" && !ValidProcessName(rule.ProcessName))
                return "Для запуска приложения укажите имя файла без пути, например cs2.exe.";
            if (rule.Event != "app" && rule.ProcessName != "")
                return "Имя файла требуется только для запуска приложения.";
            bool temperature = rule.Event is "temp" or "tempBelow";
            if (rule.Threshold < 0 || rule.Threshold > (temperature ? 120 : 100))
                return temperature ? "Температура должна быть от 0 до 120 °C." : "Порог должен быть от 0 до 100 %.";
            if (rule.From is < 0 or >= 1440 || rule.Until is < 0 or >= 1440 ||
                (rule.Event == "time" && rule.From == rule.Until))
                return "Проверьте начало и конец интервала.";
            if (rule.AdditionalActions is { Length: >= MaxActions })
                return $"В триггере может быть до {MaxActions} действий.";
            if (rule.AdditionalActions?.Any(a => a == null) == true)
                return "Проверьте список действий.";
            var targets = new HashSet<(string Kind, string Target)>();
            foreach (var action in Expand(rule))
            {
                if (action.Percent is < 0 or > 100) return "Значение слоя должно быть от 0 до 100 %.";
                bool validTarget = action.Action switch
                {
                    "mode" => action.Target is "work" or "game",
                    "show" or "hide" => StudioCatalog.Kinds.Contains(action.Target),
                    "layer" => StudioCatalog.Keys.Contains(action.Target),
                    _ => false
                };
                if (!validTarget) return "Проверьте действие и его цель.";
                var key = action.Action switch
                {
                    "mode" => ("mode", ""),
                    "layer" => ("layer", action.Target),
                    _ => ("widget", action.Target)
                };
                if (!targets.Add(key))
                    return action.Action switch
                    {
                        "mode" => "Смену режима можно указать только один раз.",
                        "layer" => "Для каждого параметра сцены оставьте одно действие.",
                        _ => "Для каждого типа виджета оставьте одно действие."
                    };
            }
        }
        return null;
    }

    // Both the watcher and the demo supply case-insensitive sets of extensionless names.
    // Reuse the suffix-free name across frames without retaining deleted profile entries.
    private static readonly ConditionalWeakTable<string, string> ProcessKeys = new();
    internal static string ProcessKey(string file) =>
        file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? ProcessKeys.GetValue(file, static name => name[..^4]) : file;

    private static bool ValidProcessName(string file)
    {
        if (file is not { Length: >= 1 and <= 100 } ||
            file.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c))) return false;
        string key = ProcessKey(file);
        if (key.Length == 0 || key.Trim() != key || key.EndsWith('.') ||
            key.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
        string stem = key.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        return stem is not ("CON" or "NUL" or "AUX" or "PRN") &&
            !(stem.Length == 4 && (stem[..3] is "COM" or "LPT") && stem[3] is >= '1' and <= '9');
    }

    internal static bool Matches(StudioTrigger rule, JungleReading cpu, bool game, bool music,
        int minute, IReadOnlySet<string> processes) => rule.Enabled && (rule.Event switch
    {
        "app" => processes.Count != 0 && processes.Contains(ProcessKey(rule.ProcessName)),
        "game" => game,
        "music" => music,
        "temp" => StudioCatalog.Signal("cpu.temp", cpu) >= rule.Threshold,
        "tempBelow" => StudioCatalog.Signal("cpu.temp", cpu) < rule.Threshold,
        "load" => StudioCatalog.Signal("cpu.load", cpu) >= rule.Threshold,
        "loadBelow" => StudioCatalog.Signal("cpu.load", cpu) < rule.Threshold,
        "time" => minute is >= 0 and < 1440 && (rule.From <= rule.Until
            ? minute >= rule.From && minute < rule.Until
            : minute >= rule.From || minute < rule.Until),
        _ => false
    });

    // Mode has already selected source. Never feed an effective layout back into the document.
    internal static StudioLayout Apply(StudioLayout source, StudioTrigger[] active) =>
        ApplyActions(source, ActionsFor(active));

    internal static StudioLayout ApplyActions(StudioLayout source, StudioTrigger[] actions)
    {
        StudioLayout layout = source;
        HashSet<string>? kinds = null, layers = null;
        List<string>? additions = null;
        foreach (var rule in actions)
        {
            if (!rule.Enabled) continue;
            string key = rule.Target;
            if (rule.Action == "layer")
            {
                if (!(layers ??= new()).Add(key)) continue;
                double value = rule.Percent / 100d;
                if (layout.Bindings.ContainsKey(key)) layout = layout.WithBinding(key, null);
                if (layout.Value(key, -1) != value) layout = layout.WithValue(key, value);
            }
            else if ((rule.Action is "show" or "hide") && (kinds ??= new()).Add(key))
            {
                bool visible = layout.Widgets.Any(w => w.Kind == key);
                if (rule.Action == "hide" && visible)
                    layout = layout with { Widgets = layout.Widgets.Where(w => w.Kind != key).ToArray() };
                else if (rule.Action == "show" && !visible)
                    (additions ??= new()).Add(key);
            }
        }

        // A hide further down the list can free a slot for a higher priority show.
        if (additions != null)
            foreach (string kind in additions)
            {
                if (layout.Widgets.Length >= 16) break;
                var widget = StudioCatalog.Create(kind, layout);
                layout = layout with { Widgets = [.. layout.Widgets, widget] };
            }
        return layout;
    }
}
