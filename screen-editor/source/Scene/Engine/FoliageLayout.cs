using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SceneEngine.LiveScenes;

internal sealed record FoliageLayout(string ImagePath, Vector4[] Bounds, Vector4[] Axes, float[] Depths,
    int Count, bool HasDepth, Vector4 Extent)
{
    internal const int MaxLeaves = 12;

    internal static FoliageLayout? Load(string directory, int width, int height)
    {
        string imagePath = Path.Combine(directory, "foliage.png");
        string layoutPath = Path.Combine(directory, "foliage.json");
        bool hasImage = File.Exists(imagePath);
        bool hasLayout = File.Exists(layoutPath);
        if (!hasImage && !hasLayout)
            return null;
        if (!hasImage || !hasLayout)
            throw new InvalidDataException("The foliage image and layout must be provided together.");

        using var stream = File.OpenRead(layoutPath);
        var layout = JsonSerializer.Deserialize<Description>(stream);
        if (layout?.Leaves is not { Length: >= 1 and <= MaxLeaves } leaves)
            throw new InvalidDataException($"Expected 1 to {MaxLeaves} leaves in foliage.json.");

        var bounds = new Vector4[MaxLeaves];
        var axes = new Vector4[MaxLeaves];
        var depths = new float[MaxLeaves];
        Vector4 extent = new(width, height, 0, 0);
        bool hasDepth = false;
        for (int index = 0; index < leaves.Length; index++)
        {
            var leaf = leaves[index];
            if (leaf is null || leaf.X < 0 || leaf.Y < 0 || leaf.Width <= 0 || leaf.Height <= 0 ||
                leaf.X >= width || leaf.Y >= height || leaf.Width > width - leaf.X || leaf.Height > height - leaf.Y)
                throw new InvalidDataException($"Invalid foliage rectangle at index {index}.");

            Vector2 anchor = ReadPoint(leaf.Anchor, width, height);
            Vector2 tip = ReadPoint(leaf.Tip, width, height);
            if (Vector2.DistanceSquared(anchor, tip) < 1)
                throw new InvalidDataException($"Foliage anchor and tip coincide at index {index}.");

            float depth = leaf.Depth ?? 1;
            if (!float.IsFinite(depth) || depth is < 0 or > 1)
                throw new InvalidDataException($"Expected foliage depth in 0..1 at index {index}.");
            depths[index] = depth;
            hasDepth |= leaf.Depth.HasValue;
            bounds[index] = new(leaf.X, leaf.Y, leaf.Width, leaf.Height);
            axes[index] = new(anchor.X, anchor.Y, tip.X, tip.Y);
            extent = new(Math.Min(extent.X, leaf.X), Math.Min(extent.Y, leaf.Y),
                Math.Max(extent.Z, leaf.X + leaf.Width), Math.Max(extent.W, leaf.Y + leaf.Height));
            for (int previous = 0; previous < index; previous++)
                if (Overlaps(bounds[index], bounds[previous]))
                    throw new InvalidDataException($"Foliage rectangles {previous} and {index} overlap.");
        }
        return new(imagePath, bounds, axes, depths, leaves.Length, hasDepth, extent);
    }

    private static Vector2 ReadPoint(float[]? values, int width, int height)
    {
        if (values is not [var x, var y] || !float.IsFinite(x) || !float.IsFinite(y) ||
            x < 0 || y < 0 || x >= width || y >= height)
            throw new InvalidDataException("Invalid foliage anchor or tip.");
        return new(x, y);
    }

    private static bool Overlaps(Vector4 first, Vector4 second) =>
        first.X < second.X + second.Z && first.X + first.Z > second.X &&
        first.Y < second.Y + second.W && first.Y + first.W > second.Y;

    private sealed record Description([property: JsonPropertyName("leaves")] Leaf?[]? Leaves);

    private sealed record Leaf(
        [property: JsonPropertyName("x")] int X,
        [property: JsonPropertyName("y")] int Y,
        [property: JsonPropertyName("width")] int Width,
        [property: JsonPropertyName("height")] int Height,
        [property: JsonPropertyName("anchor")] float[]? Anchor,
        [property: JsonPropertyName("tip")] float[]? Tip,
        [property: JsonPropertyName("depth")] float? Depth);
}
