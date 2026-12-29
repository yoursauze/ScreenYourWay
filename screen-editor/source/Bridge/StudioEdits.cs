using System.Text.Json;

namespace JungleScreen;

internal static partial class StudioTools
{
    // Called on the captured UI dispatcher after validation of the envelope and all arguments.
    internal static BridgeReply Execute(JungleController controller, string session, string tool, JsonElement args)
    {
        if (tool == "screen_capabilities") return Capabilities();
        if (tool is "screen_get_3d" or "screen_draft_3d")
            return SceneTool(controller, session, args, tool == "screen_get_3d");
        var current = controller.Document;
        if (current.Version != 1 || StudioCatalog.Validate(current) != null)
            return BridgeReply.Fail("unsupported_document", "Open a valid v1 layout in the screen editor.");

        string? Read(string key, string? fallback = null) =>
            args.TryGetProperty(key, out var item) ? item.GetString() : fallback;
        string? Label(string key, string? fallback = null) => Read(key, fallback) is { Length: > 0 } text ? text : null;
        int Number(string key, int fallback) =>
            args.TryGetProperty(key, out var item) ? item.GetInt32() : fallback;

        if (tool == "screen_get_state") return State(current, Read("mode"), false, false, null);
        if (tool == "screen_list_triggers")
            return TriggerState(controller, current, session, null, false, false);
        if (Read("session") != session)
            return BridgeReply.Fail("session_changed", "Different app session. Read screen_get_state and preview again.");
        long revision = args.GetProperty("expectedRevision").GetInt64();
        if (revision != current.Revision) return Conflict();

        bool preview = !args.TryGetProperty("preview", out var flag) || flag.GetBoolean();
        var mode = Read("mode")!;
        var next = current;
        string? changedId = null;
        bool trigger = tool.EndsWith("_trigger", StringComparison.Ordinal);
        if (tool == "screen_set_mode") next = current with { Mode = mode };
        else if (trigger)
        {
            if (EditTrigger(current, tool, args, out next, out changedId) is { } problem) return problem;
        }
        else
        {
            var layout = current.For(mode);
            var key = Read("key")!;
            switch (tool)
            {
                case "screen_set_layer":
                    layout = layout.WithValue(key, args.GetProperty("value").GetDouble());
                    break;
                case "screen_reset_layer":
                    var values = new Dictionary<string, double>(layout.Values);
                    if (!values.Remove(key))
                        return BridgeReply.Fail("not_found", "The layer has no static override in this mode.");
                    layout = layout with { Values = values };
                    break;
                case "screen_set_binding":
                    layout = layout.WithBinding(key, new StudioBinding(Read("source")!,
                        args.GetProperty("min").GetDouble(), args.GetProperty("max").GetDouble(),
                        args.TryGetProperty("invert", out var invert) && invert.GetBoolean()));
                    break;
                case "screen_remove_binding":
                    if (!layout.Bindings.ContainsKey(key))
                        return BridgeReply.Fail("not_found", "The layer has no binding in this mode.");
                    layout = layout.WithBinding(key, null);
                    break;
                case "screen_add_widget":
                case "screen_create_widget":
                {
                    if (layout.Widgets.Length >= 16) return Invalid("Maximum 16 widgets per mode.");
                    var item = StudioCatalog.Create(Read("kind", "text")!, layout);
                    if (item.Kind != "music" && args.TryGetProperty("showCover", out _))
                        return Invalid("Only music widgets support showCover.");
                    item = item with
                    {
                        Opacity = Number("opacity", item.Opacity),
                        ShowCover = !args.TryGetProperty("showCover", out var cover) || cover.GetBoolean(),
                        X = Number("x", item.X), Y = Number("y", item.Y),
                        Width = Number("width", item.Width), Height = Number("height", item.Height),
                        Text = Label("text"), Signal = Label("signal"), Format = Label("format")
                    };
                    changedId = item.Id;
                    layout = layout with { Widgets = [..layout.Widgets, item] };
                    break;
                }
                case "screen_remove_widget":
                case "screen_move_widget":
                case "screen_configure_widget":
                {
                    changedId = Read("id");
                    var widgets = layout.Widgets.ToList();
                    int index = widgets.FindIndex(item => item.Id == changedId);
                    if (index < 0) return BridgeReply.Fail("not_found", "Widget id not found in this mode.");
                    var item = widgets[index];
                    widgets.RemoveAt(index);
                    if (tool != "screen_remove_widget")
                    {
                        if (tool == "screen_configure_widget" &&
                            !args.EnumerateObject().Any(p => p.Name is "width" or "height" or "z" or "opacity" or "showCover" or "text" or "signal" or "format"))
                            return Invalid("Provide at least one widget property to change.");
                        if (item.Kind != "text" && args.EnumerateObject().Any(p => p.Name is "text" or "signal" or "format"))
                            return Invalid("Only text widgets support text, signal and format.");
                        if (item.Kind != "music" && args.TryGetProperty("showCover", out _))
                            return Invalid("Only music widgets support showCover.");
                        int z = Number("z", index);
                        if (z > widgets.Count) return Invalid("z must be an existing stack index, starting at zero.");
                        widgets.Insert(z, item with
                        {
                            X = Number("x", item.X), Y = Number("y", item.Y),
                            Width = Number("width", item.Width), Height = Number("height", item.Height),
                            Text = Label("text", item.Text), Signal = Label("signal", item.Signal),
                            Format = Label("format", item.Format),
                            Opacity = Number("opacity", item.Opacity),
                            ShowCover = args.TryGetProperty("showCover", out var cover) ? cover.GetBoolean() : item.ShowCover
                        });
                    }
                    layout = layout with { Widgets = widgets.ToArray() };
                    break;
                }
                default: return BridgeReply.Fail("unknown_tool", "Unknown operation.");
            }
            next = current.WithLayout(mode, layout);
        }

        // Catalog diagnostics are fixed messages. Never expose controller exceptions or profile details.
        if (StudioCatalog.Validate(next) is string issue) return Invalid(issue);
        if (!controller.TryApply(next, revision, preview, out _))
            return controller.Document.Revision != revision ? Conflict()
                : BridgeReply.Fail("rejected", "The editor rejected the change. Check the app and read state.");
        if (trigger) return TriggerState(controller, preview ? next : controller.Document, session, changedId, preview, !preview);
        return State(preview ? next : controller.Document, tool == "screen_set_mode" ? null : mode,
            preview, !preview, changedId);

        BridgeReply Conflict() => BridgeReply.Fail("revision_conflict",
            "The layout changed. Read screen_get_state, review changes and preview again.");

        BridgeReply State(StudioDocument doc, string? filter, bool isPreview, bool applied, string? widgetId)
        {
            var layouts = new Dictionary<string, object>();
            foreach (string key in filter == null ? new[] { "work", "game" } : [filter])
            {
                var layout = doc.For(key);
                // Explicit projection only. Never return scene options, source readings, media or free text.
                layouts[key] = new
                {
                    widgets = layout.Widgets.Select((w, z) => new
                    {
                        w.Id, w.Kind, w.X, w.Y, w.Width, w.Height, z, w.Opacity, showCover = w.Kind == "music" ? (bool?)w.ShowCover : null,
                        hasText = !string.IsNullOrEmpty(w.Text), w.Signal, w.Format
                    }),
                    values = layout.Values,
                    bindings = layout.Bindings.ToDictionary(p => p.Key, p => new
                    {
                        p.Value.Source, p.Value.Min, p.Value.Max, p.Value.Invert
                    })
                };
            }
            return BridgeReply.Success(new
            {
                session, doc.Version, doc.Revision, selectedMode = doc.Mode, controller.ActiveMode,
                controller.IsDemo, preview = isPreview, applied, widgetId, layouts
            });
        }
    }
}
