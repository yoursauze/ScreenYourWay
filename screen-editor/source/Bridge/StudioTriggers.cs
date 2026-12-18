using System.Text.Json;

namespace JungleScreen;

internal static partial class StudioTools
{
    // Keep configured executable names out of ordinary layout responses. The rule catalog
    // contains declarations only, never active processes, paths, sensor values or titles.
    private static BridgeReply TriggerState(JungleController controller, StudioDocument doc, string session,
        string? triggerId, bool preview, bool applied)
    {
        static Dictionary<string, object> Effect(StudioTrigger action)
        {
            var item = new Dictionary<string, object> { ["action"] = action.Action, ["target"] = action.Target };
            if (action.Action == "layer") item["percent"] = action.Percent;
            return item;
        }

        static Dictionary<string, object> Project(StudioTrigger rule, int position)
        {
            // Return the same choice of input forms: a single flat action or the entire ordered array.
            var result = rule.AdditionalActions is { Length: > 0 }
                ? new Dictionary<string, object> { ["actions"] = TriggerRules.Expand(rule).Select(Effect) }
                : Effect(rule);
            result["id"] = rule.Id;
            result["position"] = position;
            result["enabled"] = rule.Enabled;
            result["event"] = rule.Event;
            if (rule.Event == "app") result["processName"] = rule.ProcessName;
            if (rule.Event == "time")
            {
                result["from"] = rule.From;
                result["until"] = rule.Until;
            }
            if (rule.Event is "temp" or "tempBelow" or "load" or "loadBelow") result["threshold"] = rule.Threshold;
            return result;
        }
        return BridgeReply.Success(new
        {
            session, doc.Version, doc.Revision, controller.IsDemo, preview, applied, triggerId,
            triggers = doc.Triggers.Select(Project)
        });
    }

    // Work on a detached list. StudioCatalog.Validate checks the exact same document
    // as the UI, and TryApply checks the captured revision even for preview requests.
    private static BridgeReply? EditTrigger(StudioDocument current, string tool, JsonElement args,
        out StudioDocument next, out string? changedId)
    {
        next = current;
        var rules = current.Triggers.ToList();
        bool create = tool == "screen_create_trigger";
        string id;
        int index;
        if (create)
        {
            // Same id for preview and apply as long as the revision is unchanged.
            int suffix = 1;
            while (rules.Any(r => r.Id == "trigger_" + suffix)) suffix++;
            id = "trigger_" + suffix;
            index = rules.Count;
        }
        else
        {
            id = args.GetProperty("id").GetString()!;
            index = rules.FindIndex(r => r.Id == id);
        }
        changedId = id;
        if (index < 0) return BridgeReply.Fail("not_found", "Trigger id not found.");

        if (tool == "screen_remove_trigger")
            rules.RemoveAt(index);
        else if (tool == "screen_enable_trigger")
            rules[index] = rules[index] with { Enabled = args.GetProperty("enabled").GetBoolean() };
        else if (tool is "screen_create_trigger" or "screen_replace_trigger")
        {
            string condition = args.GetProperty("event").GetString()!;
            bool threshold = condition is "temp" or "tempBelow" or "load" or "loadBelow";
            if (args.TryGetProperty("processName", out var process) != (condition == "app"))
                return Invalid("Use processName exactly for app events.");
            if (args.TryGetProperty("threshold", out var limit) != threshold)
                return Invalid("Use threshold exactly for temperature and load events.");
            if (args.TryGetProperty("from", out var start) != (condition == "time") ||
                args.TryGetProperty("until", out var end) != (condition == "time"))
                return Invalid("Use both from and until exactly for time events.");
            JsonElement[] items = args.TryGetProperty("actions", out var array) ? [.. array.EnumerateArray()] : [args];
            var actions = new StudioTriggerAction[items.Length];
            for (int i = 0; i < items.Length; i++)
            {
                string action = items[i].GetProperty("action").GetString()!;
                if (items[i].TryGetProperty("percent", out var percent) != (action == "layer"))
                    return Invalid("Use percent exactly for layer actions.");
                actions[i] = new(action, items[i].GetProperty("target").GetString()!,
                    action == "layer" ? percent.GetInt32() : 100);
            }
            var first = actions[0];
            StudioTriggerAction[]? extra = actions.Length > 1 ? actions[1..] : null;
            // Record equality compares arrays by reference. A replay of the same list is a no-op.
            if (!create && (rules[index].AdditionalActions ?? []).SequenceEqual(extra ?? []))
                extra = rules[index].AdditionalActions;
            var rule = new StudioTrigger(id, condition, first.Action, first.Target,
                args.TryGetProperty("enabled", out var flag) ? flag.GetBoolean() : create || rules[index].Enabled,
                Percent: first.Percent, AdditionalActions: extra);
            if (condition == "app") rule = rule with { ProcessName = process.GetString()! };
            if (condition == "time") rule = rule with { From = start.GetInt32(), Until = end.GetInt32() };
            if (threshold) rule = rule with { Threshold = limit.GetInt32() };
            if (!create) rules.RemoveAt(index);
            int position = args.TryGetProperty("position", out var at) ? at.GetInt32() : index;
            if (position > rules.Count) return Invalid("Position must fit the resulting list, starting at zero.");
            rules.Insert(position, rule);
        }
        else return BridgeReply.Fail("unknown_tool", "Unknown operation.");
        if (!rules.SequenceEqual(current.Triggers)) next = current with { Triggers = rules.ToArray() };
        return null;
    }
}
