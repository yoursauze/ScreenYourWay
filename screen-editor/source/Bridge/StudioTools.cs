using System.Text.Json;

namespace JungleScreen;

internal static partial class StudioTools
{
    // One source of truth for tools/list and validation on both sides of the pipe.
    private sealed record Field(string Name, string Type, bool Required = true, string[]? Choices = null,
        double? Min = null, double? Max = null, int? Length = null, string? Help = null, Field[]? Items = null)
    {
        internal object Schema()
        {
            var result = new Dictionary<string, object> { ["type"] = Type };
            if (Choices != null) result["enum"] = Choices;
            if (Min != null) result["minimum"] = Min;
            if (Max != null) result["maximum"] = Max;
            if (Items != null && Length is int maxItems)
            {
                result["items"] = ObjectSchema(Items);
                result["minItems"] = 1;
                result["maxItems"] = maxItems;
            }
            else if (Length != null) result["maxLength"] = Length;
            if (Help != null) result["description"] = Help;
            if (Name == "preview") result["default"] = true;
            return result;
        }

        internal bool Accepts(JsonElement value)
        {
            switch (Type)
            {
                case "array" when value.ValueKind == JsonValueKind.Array && Items != null:
                    return value.GetArrayLength() > 0 && value.GetArrayLength() <= Length &&
                        value.EnumerateArray().All(item => ValidateFields(Items, item) == null);
                case "string" when value.ValueKind == JsonValueKind.String:
                    var text = value.GetString()!;
                    return (Choices == null || Choices.Contains(text)) &&
                        (Length == null || text.Length <= Length) && !text.Any(char.IsControl) &&
                        Name switch
                        {
                            "session" => Guid.TryParseExact(text, "N", out _),
                            "id" => text.Length > 0 && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'),
                            _ => true
                        };
                case "boolean":
                    return value.ValueKind is JsonValueKind.True or JsonValueKind.False;
                case "integer":
                case "number":
                    return value.ValueKind == JsonValueKind.Number &&
                        (Type != "integer" || value.TryGetInt64(out _)) &&
                        value.TryGetDouble(out var number) && double.IsFinite(number) &&
                        !(number < Min || number > Max);
                default: return false;
            }
        }
    }

    private sealed record Tool(string Description, bool ReadOnly, Field[] Fields);

    private static readonly Field Mode = new("mode", "string", Choices: ["work", "game"]);
    private static readonly Field Id = new("id", "string", Length: 48, Help: "Widget id in this mode from screen_get_state.");
    private static readonly Field Key = new("key", "string", Choices: StudioCatalog.Keys);
    private static readonly Field X = new("x", "integer", Min: 0, Max: 959);
    private static readonly Field Y = new("y", "integer", Min: 0, Max: 479);
    private static readonly Field Width = new("width", "integer", false, Min: 1, Max: 960);
    private static readonly Field Height = new("height", "integer", false, Min: 1, Max: 480);
    private static readonly Field Text = new("text", "string", false, Length: 64,
        Help: "Literal single-line label, up to 64 UTF-16 units. Empty clears it. Do not send secrets.");
    private static readonly Field Signal = new("signal", "string", false, ["", .. StudioCatalog.Signals],
        Help: "Empty clears the signal.");
    private static readonly Field Format = new("format", "string", false, ["", "0", "0.0", "0.00"],
        Help: "Empty resets numeric formatting.");
    private static readonly Field Opacity = new("opacity", "integer", false, Min: 10, Max: 100, Help: "Opacity as a percentage.");
    private static readonly Field ShowCover = new("showCover", "boolean", false, Help: "Music only. Show the album cover.");
    private static readonly Field[] Position = [X with { Required = false }, Y with { Required = false }, Width, Height, Opacity];
    private static readonly Field TriggerId = new("id", "string", Length: 48, Help: "Exact rule id from screen_list_triggers.");
    private static readonly Field TriggerEnabled = new("enabled", "boolean");
    private static readonly string[] TriggerEvents = ["app", "game", "music", "temp", "tempBelow", "load", "loadBelow", "time"];
    private static readonly string[] TriggerActions = ["mode", "show", "hide", "layer"];
    private static readonly Field TriggerAction = new("action", "string", Choices: TriggerActions);
    private static readonly Field TriggerTarget = new("target", "string",
        Choices: ["work", "game", .. StudioCatalog.Kinds, .. StudioCatalog.Keys.Except(StudioCatalog.Kinds)],
        Help: "mode: work/game. show/hide: widget kind. layer: layer key.");
    private static readonly Field TriggerPercent = new("percent", "integer", false, Min: 0, Max: 100,
        Help: "Required only for layer. Temporary strength in percent.");
    private static readonly Field[] TriggerFields =
    [
        new("event", "string", Choices: TriggerEvents, Help: "A condition. The effects last while true. temp and load use >=, Below uses <."),
        new("actions", "array", false, Length: TriggerRules.MaxActions, Items: [TriggerAction, TriggerTarget, TriggerPercent],
            Help: "Ordered effects for one condition. Use actions OR top-level action and target. One mode, one effect per widget kind or layer."),
        TriggerAction with { Required = false, Help = "Single effect only. Requires target. Omit when using actions." },
        TriggerTarget with { Required = false },
        TriggerPercent,
        TriggerEnabled with { Required = false, Help = "Enabled on creation unless false. Preserved on replacement unless specified." },
        new("processName", "string", false, Length: 100, Help: "Required only for app. Executable name, optionally ending in .exe. No path or pattern."),
        new("threshold", "integer", false, Min: 0, Max: 120, Help: "Required only for temp or load, including Below. Degrees Celsius 0..120 or load 0..100."),
        new("from", "integer", false, Min: 0, Max: 1439, Help: "Required only for time. Local minute of day, inclusive."),
        new("until", "integer", false, Min: 0, Max: 1439, Help: "Required only for time. Local minute of day, exclusive. May wrap past midnight."),
        new("position", "integer", false, Min: 0, Max: 31, Help: "Priority index. First rule wins per target. Omit to append or keep the current index.")
    ];

    private static Tool Edit(string description, params Field[] fields) => new(description, false,
    [
        new("session", "string", Length: 32, Help: "Session from screen_get_state."),
        new("version", "integer", Min: 1, Max: 1, Help: "Document schema version from screen_get_state."),
        new("expectedRevision", "integer", Min: 0, Help: "Exact revision from screen_get_state."),
        new("preview", "boolean", false, Help: "Defaults to true (validate only). Use false to apply after approval."),
        ..fields
    ]);

    private static readonly Dictionary<string, Tool> Tools = new(StringComparer.Ordinal)
    {
        ["screen_capabilities"] = new("List available widgets, signals, layer keys and limits offline.", true, []),
        ["screen_get_3d"] = new("Read applied 3D scene, catalog, session and independent 3D revision. Names and geometry omitted.", true, []),
        ["screen_draft_3d"] = Edit("Stage a 3D draft only. Use session and revision from screen_get_3d. User opens and applies in Studio.",
            new Field("scene", "string", Length: 20000, Help: "Compact JSON v1 {version:1,objects:[{id,shape,name,color,values,body,tracks,links}],world:{ocean,snow,values}}. Use existing mesh IDs. No geometry. Tracks: property -> {to,seconds}. Body: fixed/free/float.")),
        ["screen_get_state"] = new("Read session, schema, revision, modes and layout. User labels are hidden. Omit mode for both layouts.",
            true, [Mode with { Required = false }]),
        ["screen_set_mode"] = Edit("Select a mode or automatic switching, preserving both layouts.",
            Mode with { Choices = ["work", "game", "auto"] }),
        ["screen_add_widget"] = Edit("Add a built-in widget. Omit geometry to use automatic placement.",
            [Mode, new("kind", "string", Choices: StudioCatalog.Kinds.Where(k => k != "text").ToArray()), ..Position, ShowCover]),
        ["screen_create_widget"] = Edit("Create a text widget with a literal label, an allowed signal, or both. No scripts or templates.",
            [Mode, Text, Signal, Format, ..Position]),
        ["screen_move_widget"] = Edit("Set absolute top-left pixel coordinates. Canvas is 960 by 480.",
            Mode, Id, X, Y),
        ["screen_configure_widget"] = Edit("Change size, opacity, cover visibility for music or stack index (0 = back). Text, signal and format apply only to text widgets. Omitted fields are preserved.",
            Mode, Id, Width, Height, new("z", "integer", false, Min: 0, Max: 15), Text, Signal, Format, Opacity, ShowCover),
        ["screen_remove_widget"] = Edit("Remove one widget by exact id from one mode.", Mode, Id),
        ["screen_set_layer"] = Edit("Set layer strength from 0 to 1. This is the fallback while bound.",
            Mode, Key, new("value", "number", Min: 0, Max: 1)),
        ["screen_reset_layer"] = Edit("Remove one static override, keeping any binding. With no binding this restores the scene default, including sensor-driven waterLevel and waterActivity.",
            Mode, Key),
        ["screen_set_binding"] = Edit("Map a signal to layer strength. Min must be below max. Clamps to 0..1. Invert defaults to false.",
            Mode, Key, new("source", "string", Choices: StudioCatalog.Signals), new("min", "number"),
            new("max", "number"), new("invert", "boolean", false)),
        ["screen_remove_binding"] = Edit("Restore static layer strength by removing its binding.", Mode, Key),
        ["screen_list_triggers"] = new("Read global rules in priority order, including configured executable names. No running process list.", true, []),
        ["screen_create_trigger"] = Edit("Create one global rule with actions or a single action and target. Returns triggerId. Use screen_list_triggers first.", TriggerFields),
        ["screen_replace_trigger"] = Edit("Replace the condition and ALL actions of a rule. Keeps its id. Use actions or a single action and target.", [TriggerId, .. TriggerFields]),
        ["screen_enable_trigger"] = Edit("Enable or disable a rule, preserving its condition, actions and priority.", TriggerId, TriggerEnabled),
        ["screen_remove_trigger"] = Edit("Remove a global rule by exact id.", TriggerId)
    };

    private static object ObjectSchema(Field[] fields) => new
    {
        type = "object",
        properties = fields.ToDictionary(field => field.Name, field => field.Schema()),
        required = fields.Where(field => field.Required).Select(field => field.Name).ToArray(),
        additionalProperties = false
    };

    internal static readonly object[] Definitions = Tools.Select(pair => (object)new
    {
        name = pair.Key,
        description = pair.Value.Description,
        inputSchema = ObjectSchema(pair.Value.Fields),
        annotations = new
        {
            readOnlyHint = pair.Value.ReadOnly,
            destructiveHint = !pair.Value.ReadOnly && pair.Key is not ("screen_create_widget" or "screen_add_widget" or "screen_create_trigger"),
            openWorldHint = false
        }
    }).ToArray();

    internal static bool Known(string tool) => Tools.ContainsKey(tool);

    internal static BridgeReply? Validate(string name, JsonElement args)
    {
        if (!Tools.TryGetValue(name, out var tool))
            return BridgeReply.Fail("unknown_tool", "Unknown screen editor tool.");
        if (ValidateFields(tool.Fields, args) is { } problem) return problem;
        if (name is "screen_create_trigger" or "screen_replace_trigger")
        {
            if (args.TryGetProperty("actions", out _))
            {
                if (args.EnumerateObject().Any(p => p.Name is "action" or "target" or "percent"))
                    return Invalid("Use actions or top-level action and target, never both.");
            }
            else if (!args.TryGetProperty("action", out _) || !args.TryGetProperty("target", out _))
                return Invalid("Provide actions or both action and target.");
        }
        return null;
    }

    private static BridgeReply? ValidateFields(Field[] fields, JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object ||
            args.EnumerateObject().Any(p => !fields.Any(f => f.Name == p.Name)))
            return Invalid("Use only the properties declared by tools/list.");
        foreach (var field in fields)
        {
            if (!args.TryGetProperty(field.Name, out var value))
            {
                if (field.Required) return Invalid($"Missing {field.Name}.");
            }
            else if (!field.Accepts(value))
                return Invalid($"Invalid {field.Name}. Check type, range and choices in tools/list.");
        }
        return null;
    }

    internal static BridgeReply Capabilities() => BridgeReply.Success(new
    {
        version = 1, modes = new[] { "work", "game" }, automaticMode = "auto",
        canvas = new { width = 960, height = 480 }, maxWidgetsPerMode = 16,
        widgets = StudioCatalog.Kinds.Select(kind =>
        {
            var (width, height) = StudioCatalog.Minimum(kind);
            return new { kind, minWidth = width, minHeight = height };
        }),
        layers = StudioCatalog.Keys,
        signals = StudioCatalog.Signals,
        triggers = new { maxRules = 32, maxActionsPerRule = TriggerRules.MaxActions, events = TriggerEvents,
            actions = TriggerActions, firstMatchPerTarget = true },
        units = new Dictionary<string, string> { ["cpu.temp"] = "°C", ["cpu.load"] = "%", ["cpu.freq"] = "GHz" },
        tools = Tools.Keys, previewByDefault = true, labelsRedacted = true
    });

    private static BridgeReply Invalid(string message) => BridgeReply.Fail("invalid_arguments", message);
}
