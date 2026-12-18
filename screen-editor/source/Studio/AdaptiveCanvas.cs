using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace JungleScreen;

// A single output requests a frame only when ready to encode it. All widget providers
// remain on the renderer thread and see exactly the sample used for the scene.
internal sealed partial class JungleSceneService
{
    private sealed record PanelRequest(DisplayProfile Profile, SceneOptions Options);
    private PanelRequest? request;
    private Bitmap? response;
    private StudioLayout? responseLayout;
    private long responseEpoch;

    internal Bitmap? TakePanelFrame(DisplayProfile profile, SceneOptions options)
    {
        lock (frameGate)
        {
            if (request?.Profile != profile || !ReferenceEquals(request.Options, options))
            {
                response?.Dispose();
                response = null;
                request = new(profile, options);
            }
            if (response == null) return null;
            var image = response;
            response = null;
            request = null;
            if (responseEpoch == Volatile.Read(ref pauseEpoch) && !Volatile.Read(ref paused) &&
                ReferenceEquals(controller.Layout, responseLayout) && ReferenceEquals(options, settings()))
                return image;

            image.Dispose();
            return null;
        }
    }

    internal void ForgetPanel()
    {
        lock (frameGate)
        {
            response?.Dispose();
            response = null;
            request = null;
            responseLayout = null;
        }
    }

    private void PreparePanel(Bitmap background, StudioLayout selected, SceneOptions options, long epoch,
        JungleReading reading, JungleWeatherReadout? weather, StudioMusic music, StudioGame game)
    {
        PanelRequest target;
        lock (frameGate)
        {
            if (request == null || response != null || !ReferenceEquals(request.Options, options)) return;
            target = request;
        }
        var image = AdaptiveCanvas.Compose(background, target.Profile, options.Rotation, selected.Widgets,
            (canvas, tile, bounds) => DrawWidget(canvas, tile, bounds, reading, weather, music, game));
        lock (frameGate)
        {
            if (!ReferenceEquals(request, target)) { image.Dispose(); return; }
            responseLayout = selected;
            responseEpoch = epoch;
            response = image;
        }
    }

    // One scratch buffer belongs to the renderer. The common opaque path bypasses it.
    private Bitmap? translucent;
    private void DrawWidget(Bitmap frame, StudioWidget widget, Rectangle bounds, JungleReading reading,
        JungleWeatherReadout? weather, StudioMusic music, StudioGame game)
    {
        if (widget.Opacity == 100)
        {
            PaintWidget(frame, widget, bounds, reading, weather, music, game);
            return;
        }
        if (translucent == null || translucent.Width < bounds.Width || translucent.Height < bounds.Height)
        {
            var next = new Bitmap(Math.Max(bounds.Width, translucent?.Width ?? 0),
                Math.Max(bounds.Height, translucent?.Height ?? 0), PixelFormat.Format32bppPArgb);
            translucent?.Dispose();
            translucent = next;
        }
        var crop = new Rectangle(Point.Empty, bounds.Size);
        using (var buffer = Graphics.FromImage(translucent))
        {
            buffer.CompositingMode = CompositingMode.SourceCopy;
            buffer.FillRectangle(Brushes.Transparent, crop);
        }
        PaintWidget(translucent, widget, crop, reading, weather, music, game);
        CompositeWidget(frame, translucent, bounds, widget.Opacity);
    }

    internal static void CompositeWidget(Bitmap frame, Bitmap tile, Rectangle bounds, int opacity)
    {
        using var g = Graphics.FromImage(frame);
        using var alpha = new ImageAttributes();
        alpha.SetColorMatrix(new ColorMatrix { Matrix33 = opacity / 100f });
        g.DrawImage(tile, bounds, 0, 0, bounds.Width, bounds.Height, GraphicsUnit.Pixel, alpha);
    }

    private static void PaintWidget(Bitmap frame, StudioWidget widget, Rectangle bounds, JungleReading reading,
        JungleWeatherReadout? weather, StudioMusic music, StudioGame game)
    {
        switch (widget.Kind)
        {
            case "weather": StudioWeather.Draw(frame, bounds, weather); break;
            case "music": music.Draw(frame, bounds, widget.ShowCover); break;
            case "fps": game.Draw(frame, bounds); break;
            default: JungleTemperatureOverlay.DrawWidget(frame, bounds, widget, reading); break;
        }
    }
}

internal static class AdaptiveCanvas
{
    internal static bool Supports(DisplayProfile profile) =>
        profile.Choice is { Adaptive: true, Fill: false } &&
        (profile.IsRound && profile.NativeSize == new Size(360, 360) || profile.NativeSize == new Size(480, 1280));

    internal static Bitmap Compose(Bitmap background, DisplayProfile profile, int globalRotation,
        StudioWidget[] widgets, Action<Bitmap,StudioWidget,Rectangle> draw)
    {
        int angle = ((profile.Choice?.Rotation ?? 0) + globalRotation) % 360;
        var size = profile.NativeSize;
        if (angle is 90 or 270) size = new Size(size.Height, size.Width);
        var image = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
        try
        {
            using (var g = Graphics.FromImage(image))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                var area = new Rectangle(Point.Empty, size);
                using var edges = new ImageAttributes();
                edges.SetWrapMode(WrapMode.TileFlipXY);
                if (profile.IsRound)
                {
                    // CPU chamber is on the right, not in the middle of the source.
                    g.DrawImage(background, area, 456, 0, 480, 480, GraphicsUnit.Pixel, edges);
                    Stack(g, widgets, new Rectangle(57, 57, 246, 246), 246, 4, draw);
                }
                else if (size.Height > size.Width)
                {
                    // Detail of the heat sink runs behind the cards. The chamber stays intact above them.
                    g.DrawImage(background, area, 42, 0, 180, 480, GraphicsUnit.Pixel, edges);
                    using var shade = new SolidBrush(Color.FromArgb(110, 0, 15, 20));
                    g.FillRectangle(shade, area);
                    g.DrawImage(background, new Rectangle(0,0,480,480), 456,0,480,480,GraphicsUnit.Pixel,edges);
                    // Preserve a large temperature on the physical chip even in portrait.
                    // Additional compact CPU cards stay in the stack with the user's other widgets.
                    var hero = widgets.FirstOrDefault(IsLargeTemperature);
                    if (hero != null)
                    {
                        using var tile = new Bitmap(234, 150, PixelFormat.Format32bppPArgb);
                        draw(tile, hero, new Rectangle(0, 0, tile.Width, tile.Height));
                        g.DrawImageUnscaled(tile, 123, 182);
                        widgets = widgets.Where(w => w.Id != hero.Id).ToArray();
                    }
                    Stack(g, widgets, new Rectangle(24, 504, 432, 752), 432, 16, draw);
                }
                else
                {
                    g.DrawImage(background, area, 0, 60, 960, 360, GraphicsUnit.Pixel, edges);
                    Stack(g, widgets, new Rectangle(24, 20, 455, 440), 360, 9, draw);
                }
            }

            // The chosen physical mounting and the device's wire orientation are independent.
            int wire = profile.Rotation == RotateFlipType.Rotate270FlipNone ? 270 : 0;
            switch ((angle + wire) % 360)
            {
                case 90: image.RotateFlip(RotateFlipType.Rotate90FlipNone); break;
                case 180: image.RotateFlip(RotateFlipType.Rotate180FlipNone); break;
                case 270: image.RotateFlip(RotateFlipType.Rotate270FlipNone); break;
            }
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    private static bool IsLargeTemperature(StudioWidget w) => w.Kind == "cpu" && w.Width < 2 * w.Height;

    private static void Stack(Graphics g, StudioWidget[] widgets, Rectangle area, int width, int gap,
        Action<Bitmap,StudioWidget,Rectangle> draw)
    {
        if (widgets.Length == 0) return;
        var order = widgets.OrderBy(w => w.Y).ThenBy(w => w.X).ToArray();
        int TileHeight(StudioWidget w) => width == 246 ? w.Kind switch
        {
            "cpu" when order.Length <= 3 && IsLargeTemperature(w) => 128,
            "music" => 62, "weather" => 54, "fps" => 54, _ => 38
        } : w.Kind switch
        {
            "music" => 126, "weather" => 128, "fps" => 110, "clock" when width == 432 => 108, _ => 70
        };
        int height = order.Sum(TileHeight) + gap * (order.Length - 1);
        using var cards = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        int y = 0;
        foreach (var widget in order)
        {
            int h = TileHeight(widget);
            draw(cards, widget, new Rectangle(0, y, width, h));
            y += h + gap;
        }
        double scale = Math.Min((double)area.Width / width, (double)area.Height / height);
        int xSize = (int)Math.Round(width * scale), ySize = (int)Math.Round(height * scale);
        var dest = new Rectangle(area.X + (area.Width - xSize) / 2, area.Y + (area.Height - ySize) / 2, xSize, ySize);
        if (dest.Size == cards.Size) g.DrawImageUnscaled(cards, dest.Location);
        else g.DrawImage(cards, dest);
    }
}
