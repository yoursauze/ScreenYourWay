using System.Numerics;
using Raylib_cs;
using Color = Raylib_cs.Color;
using Image = Raylib_cs.Image;

namespace SceneEngine.LiveScenes;

internal sealed class SceneMaps : IDisposable
{
    public Texture2D Base { get; }
    public Texture2D Front { get; }
    public Texture2D Mask { get; }
    public Texture2D Atlas { get; }
    public Texture2D Optics { get; }
    public bool HasBoard { get; }
    public FoliageLayout? Foliage { get; }
    public RenderTexture2D Target { get; }
    // Top-left origin and extent, in native pixels.
    public Vector4 Chamber { get; } = new(0, 0, 1, 1);

    public SceneMaps(string directory, int width, int height, bool findChamber)
    {
        try
        {
            Base = LoadMap(Path.Combine(directory, "base.png"), width, height, false, out _);
            string frontPath = Path.Combine(directory, "front.png");
            Foliage = findChamber ? FoliageLayout.Load(directory, width, height) : null;
            Front = Foliage is { } foliage
                ? LoadLayerAtlas(frontPath, foliage.ImagePath, width, height)
                : LoadMap(frontPath, width, height, false, out _);
            Mask = LoadMap(Path.Combine(directory, "mask.png"), width, height, findChamber, out var chamber);
            Chamber = chamber;
            Atlas = LoadMap(Path.Combine(directory, "light.png"), width, 2 * height, false, out _);
            string opticsPath = Path.Combine(directory, "optics.png");
            string boardPath = Path.Combine(directory, "board.png");
            HasBoard = findChamber && File.Exists(boardPath);
            if (HasBoard)
                Optics = LoadLayerAtlas(opticsPath, boardPath, width, height);
            else if (findChamber && File.Exists(opticsPath))
                Optics = LoadMap(opticsPath, width, height, false, out _);
            Target = Raylib.LoadRenderTexture(width, height);
            if (Target.Id == 0 || !Rlgl.FramebufferComplete(Target.Id))
                throw new InvalidOperationException($"Could not create the {width}x{height} scene target.");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static Texture2D LoadMap(string path, int width, int height, bool findChamber, out Vector4 chamber)
    {
        Image image = ReadMap(path, width, height);
        try
        {
            chamber = findChamber ? FindChamber(image) : new Vector4(0, 0, 1, 1);
            return Upload(image, path);
        }
        finally
        {
            Raylib.UnloadImage(image);
        }
    }

    private static unsafe Texture2D LoadLayerAtlas(string upperPath, string lowerPath, int width, int height)
    {
        Image upper = default, lower = default, atlas = default;
        try
        {
            upper = ReadMap(upperPath, width, height);
            lower = ReadMap(lowerPath, width, height);
            atlas = Raylib.GenImageColor(width, 2 * height, Color.Blank);
            if (atlas.Data == null)
                throw new InvalidOperationException($"Could not allocate the texture atlas for '{upperPath}'.");

            // Preserve input bytes (including straight alpha and linear data) and keep the upper layer first.
            int layerSize = width * height * 4;
            var pixels = new Span<byte>(atlas.Data, 2 * layerSize);
            new ReadOnlySpan<byte>(upper.Data, layerSize).CopyTo(pixels[..layerSize]);
            new ReadOnlySpan<byte>(lower.Data, layerSize).CopyTo(pixels[layerSize..]);
            return Upload(atlas, upperPath);
        }
        finally
        {
            if (atlas.Data != null) Raylib.UnloadImage(atlas);
            if (lower.Data != null) Raylib.UnloadImage(lower);
            if (upper.Data != null) Raylib.UnloadImage(upper);
        }
    }

    private static unsafe Image ReadMap(string path, int width, int height)
    {
        // .NET handles Unicode paths even on systems where native fopen uses an ANSI code page.
        Image image = Raylib.LoadImageFromMemory(".png", File.ReadAllBytes(path));
        try
        {
            if (image.Data == null || image.Width != width || image.Height != height)
                throw new InvalidDataException($"Expected a {width}x{height} PNG at '{path}', got {image.Width}x{image.Height}.");
            Raylib.ImageFormat(ref image, PixelFormat.UncompressedR8G8B8A8);
            if (image.Data == null || image.Format != PixelFormat.UncompressedR8G8B8A8)
                throw new InvalidDataException($"Could not decode '{path}' as RGBA8.");
            return image;
        }
        catch
        {
            if (image.Data != null)
                Raylib.UnloadImage(image);
            throw;
        }
    }

    private static Texture2D Upload(Image image, string path)
    {
        var texture = Raylib.LoadTextureFromImage(image);
        if (texture.Id == 0)
            throw new InvalidDataException($"Could not upload '{path}'.");
        Raylib.SetTextureFilter(texture, TextureFilter.Bilinear);
        Raylib.SetTextureWrap(texture, TextureWrap.Clamp);
        return texture;
    }

    private static unsafe Vector4 FindChamber(Image image)
    {
        var data = (byte*)image.Data;
        int left = image.Width, top = image.Height, right = -1, bottom = -1;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                if (data[(y * image.Width + x) * 4] == 0)
                    continue;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = y;
            }
        }
        return right < left ? new Vector4(0, 0, 1, 1) : new Vector4(left, top, right - left + 1, bottom - top + 1);
    }

    public void Dispose()
    {
        if (Target.Id != 0) Raylib.UnloadRenderTexture(Target);
        if (Optics.Id != 0) Raylib.UnloadTexture(Optics);
        if (Atlas.Id != 0) Raylib.UnloadTexture(Atlas);
        if (Mask.Id != 0) Raylib.UnloadTexture(Mask);
        if (Front.Id != 0) Raylib.UnloadTexture(Front);
        if (Base.Id != 0) Raylib.UnloadTexture(Base);
    }
}
