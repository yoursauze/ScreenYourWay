using System.Text.Json;
using JungleScreen.Scenes;

namespace JungleScreen;

internal sealed partial class JungleController
{
    internal Scene? AssistantDraft { get; set; }
    internal long SceneRevision { get; set; }
}

internal static partial class StudioTools
{
    private static BridgeReply SceneTool(JungleController controller, string session, JsonElement args, bool read)
    {
        var current = controller.Custom?.Document;
        if (read)
        {
            // Do not expose user labels, triangle data, paths or hardware samples.
            return BridgeReply.Success(new
            {
                session, version = 1, revision = controller.SceneRevision,
                shapes = Catalog.Shapes.Keys, properties = Catalog.Properties, signals = Catalog.Signals.Keys,
                worldRanges = World.Ranges, operations = Patch.Operations, landscapes = Scenery.Kinds,
                scene = current == null ? null : new
                {
                    current.Version, current.Camera, current.World, current.Nodes, current.ShowWidgets, current.Landscape,
                    objects = current.Objects.Select(p => new { p.Id, p.Shape, p.Color, p.Body, p.Parent, p.Values, p.Links, p.Tracks, p.Clip })
                }
            });
        }
        if (args.GetProperty("session").GetString() != session ||
            args.GetProperty("expectedRevision").GetInt64() != controller.SceneRevision)
            return BridgeReply.Fail("conflict", "Read screen_get_3d and preview again.");
        try
        {
            var json = args.GetProperty("scene").GetString()!;
            using var document=JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("objects",out var list) || list.ValueKind!=JsonValueKind.Array ||
                list.EnumerateArray().Any(p=>p.ValueKind!=JsonValueKind.Object || p.TryGetProperty("geometry",out _) || p.TryGetProperty("texture",out _)))
                return Invalid("Use existing asset IDs only.");
            var next = JsonSerializer.Deserialize<Scene>(json, Scene.Json);
            if (next == null || next.Objects.Count > Catalog.Limit || next.Objects.Count==0 && next.Landscape=="none") return Invalid("Expected objects or a landscape.");
            for (int i = 0; i < next.Objects.Count; i++)
            {
                var part = next.Objects[i];
                if (part == null || part.Geometry != null) return Invalid("Use existing mesh IDs or primitives.");
                var original = current?.Objects.Find(x => x.Id == part.Id);
                if (original != null)
                    next.Objects[i] = part with { Name = original.Name, Texture = original.Texture, Geometry = part.Shape == "mesh" ? original.Geometry : null };
            }
            next.Validate();
            bool preview = !args.TryGetProperty("preview", out var flag) || flag.GetBoolean();
            if (!preview)
            {
                controller.AssistantDraft = next;
                controller.SceneRevision++;
            }
            return BridgeReply.Success(new { preview, revision = controller.SceneRevision, objects = next.Objects.Count,
                staged = !preview, applied = false });
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            return Invalid("Invalid scene v1. Check IDs, property ranges, links, tracks and parent cycles.");
        }
    }
}
