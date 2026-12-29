using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace JungleScreen;

internal sealed partial class JungleController
{
    internal Bitmap? TakeLiveFrame(DisplayProfile profile, LocalScene? server) =>
        scene.TakePanelFrame(profile, Options, server);
}

// Windows keeps one active request between ticks. USB requests one frame at a time.
// All widget providers remain on the renderer thread and use the scene's sample.
internal sealed partial class JungleSceneService
{
    private sealed record PanelRequest(DisplayProfile Profile, SceneOptions Options, LocalScene? Server)
    {
        internal bool Continuous { get; } = Profile.Name == "Windows" && AdaptiveCanvas.Supports(Profile);
        // Only the renderer touches the cache. Dropping the request releases its layout.
        internal AdaptiveCanvas.LayoutCache? Cache { get; } = Profile.Name == "Windows" ? new() : null;
    }

    private sealed record PanelFrame(Bitmap Image, StudioLayout Layout, long Epoch);
    private PanelRequest? request;
    private PanelFrame? response, prepared;
    private long preparedAt;

    // PreparePanel runs before PublishFrame finishes painting the preview. Until it
    // advances frameNumber under frameGate, a tick can still take the previous frame.
    private void PromotePanel()
    {
        if (prepared == null || preparedAt == frameNumber) return;
        response?.Image.Dispose();
        response = prepared;
        prepared = null;
    }

    private bool IsCurrentPanel(StudioLayout layout, SceneOptions options, long epoch) =>
        !Volatile.Read(ref paused) && epoch == Volatile.Read(ref pauseEpoch) &&
        ReferenceEquals(controller.Layout, layout) && ReferenceEquals(settings(), options);

    internal Bitmap? TakePanelFrame(DisplayProfile profile, SceneOptions options, LocalScene? server = null)
    {
        lock (frameGate)
        {
            if (request?.Profile != profile || request.Server != server || !ReferenceEquals(request.Options, options))
            {
                ClearPanel();
                request = new(profile, options, server);
                return null;
            }
            PromotePanel();
            if (response is not { } frame) return null;
            response = null;
            if (!request.Continuous) request = null;
            if (IsCurrentPanel(frame.Layout, options, frame.Epoch)) return frame.Image;

            frame.Image.Dispose();
            return null;
        }
    }

    internal void ForgetPanel()
    {
        lock (frameGate) ClearPanel();
    }

    private void ClearPanel()
    {
        request = null;
        response?.Image.Dispose();
        prepared?.Image.Dispose();
        response = prepared = null;
    }

    private void PreparePanel(Bitmap background, StudioLayout selected, SceneOptions options, long epoch,
        JungleReading reading, JungleWeatherReadout? weather, StudioMusic music, StudioGame game, bool showWidgets=true)
    {
        PanelRequest target;
        lock (frameGate)
        {
            if (request == null || !ReferenceEquals(request.Options, options) ||
                (!request.Continuous && response != null) || !IsCurrentPanel(selected, options, epoch)) return;
            PromotePanel();
            target = request;
        }
        if (target.Server is { ReadyForFrame: false }) return;
        var image = AdaptiveCanvas.Compose(background, target.Profile, options.Rotation, showWidgets ? selected.Widgets : [],
            (canvas, tile, bounds) => DrawWidget(canvas, tile, bounds, reading, weather, music, game), target.Cache, Custom != null, fitScene:!showWidgets);
        FinishPanel(target, new(image, selected, epoch));
    }

    private void FinishPanel(PanelRequest target, PanelFrame frame)
    {
        lock (frameGate)
        {
            // A reset followed by an equal profile is still a different request.
            if (!ReferenceEquals(request, target) || !IsCurrentPanel(frame.Layout, target.Options, frame.Epoch))
            {
                frame.Image.Dispose();
                return;
            }
            if (target.Continuous)
            {
                preparedAt = frameNumber;
                prepared = frame;
            }
            else response = frame;
        }
    }

    // One scratch buffer belongs to the renderer. The common opaque path bypasses it.
    private Bitmap? translucent;
    private void DrawWidget(Bitmap frame, StudioWidget widget, Rectangle bounds, JungleReading reading,
        JungleWeatherReadout? weather, StudioMusic music, StudioGame game) =>
        RenderWidget(frame, widget, bounds, reading, weather, music, game, ref translucent);

    internal static void RenderWidget(Bitmap frame, StudioWidget widget, Rectangle bounds, JungleReading reading,
        JungleWeatherReadout? weather, StudioMusic music, StudioGame game, ref Bitmap? scratch)
    {
        // Music and FPS skip undersized tiles, and FPS also rejects tiles above
        // the editor's canvas size. Render at one legal scale before resampling.
        var (minWidth, minHeight) = StudioCatalog.Minimum(widget.Kind);
        double minimum = Math.Max((double)minWidth / bounds.Width, (double)minHeight / bounds.Height);
        double maximum = Math.Min(960d / bounds.Width, 480d / bounds.Height);
        double scale = Math.Clamp(1, minimum, maximum);
        if (widget.Opacity == 100 && scale == 1)
        {
            PaintWidget(frame, widget, bounds, reading, weather, music, game);
            return;
        }
        int width = (int)Math.Round(bounds.Width * scale), height = (int)Math.Round(bounds.Height * scale);
        if (scratch == null || scratch.Width < width || scratch.Height < height)
        {
            var next = new Bitmap(Math.Max(width, scratch?.Width ?? 0),
                Math.Max(height, scratch?.Height ?? 0), PixelFormat.Format32bppPArgb);
            scratch?.Dispose();
            scratch = next;
        }
        using (var buffer = Graphics.FromImage(scratch)) buffer.Clear(Color.Transparent);
        PaintWidget(scratch, widget, new Rectangle(0, 0, width, height), reading, weather, music, game);
        CompositeWidget(frame, scratch, bounds, widget.Opacity, new Size(width, height));
    }

    internal static void CompositeWidget(Bitmap frame, Bitmap tile, Rectangle bounds, int opacity, Size? painted = null)
    {
        var size = painted ?? bounds.Size;
        using var g = Graphics.FromImage(frame);
        if (size != bounds.Size)
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
        }
        using var alpha = new ImageAttributes();
        alpha.SetColorMatrix(new ColorMatrix { Matrix33 = opacity / 100f });
        g.DrawImage(tile, bounds, 0, 0, size.Width, size.Height, GraphicsUnit.Pixel, alpha);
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
        profile.NativeSize is { Width: >= 160 and <= 2560, Height: >= 160 and <= 2560 } &&
        !(profile.NativeSize == JungleSceneService.NativeSize &&
            profile.Name is "Flow" or "Jungle Pro Flow 360" or "Jungle Leopard Pro Flow 360");

    internal sealed class LayoutCache
    {
        private StudioWidget[]? previous;
        private UniversalLayout? layout;
        private Size lastSize;
        private bool lastRound, lastCentered;

        internal UniversalLayout Get(Size size, bool round, StudioWidget[] widgets, bool centered = false)
        {
            // Published documents replace the widget array on edits. Signal values
            // and animated pixels change every frame without moving the tiles.
            if (layout == null || previous != widgets || size != lastSize || round != lastRound || centered != lastCentered)
            {
                layout = new UniversalLayout(size, round, widgets, centered);
                lastCentered = centered;
                previous = widgets;
                lastSize = size;
                lastRound = round;
            }
            return layout;
        }
    }

    internal static Bitmap Compose(Bitmap background, DisplayProfile profile, int globalRotation,
        StudioWidget[] widgets, Action<Bitmap,StudioWidget,Rectangle> draw, LayoutCache? cache = null, bool centered = false, bool fitScene = false)
    {
        // Windows already supplies an oriented, bounded output size. The USB
        // installation setting must not turn a monitor upside down.
        int angle = ((profile.Choice?.Rotation ?? 0) + (profile.Name == "Windows" ? 0 : globalRotation)) % 360;
        var size = profile.NativeSize;
        if (angle is 90 or 270) size = new Size(size.Height, size.Width);
        var layout = cache?.Get(size, profile.IsRound, widgets, centered) ?? new UniversalLayout(size, profile.IsRound, widgets, centered);
        var image = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
        try
        {
            if (fitScene && widgets.Length==0) Fit(image,background,profile.IsRound);
            else DrawBackground(image, background, layout, centered);
            foreach (var (widget, bounds) in layout.Cards)
                draw(image, widget, bounds);

            // Wire orientation is relative to the native panel, never to the source scene.
            int wire = profile.Rotation switch
            {
                RotateFlipType.RotateNoneFlipNone => 0,
                RotateFlipType.Rotate90FlipNone => 90,
                RotateFlipType.Rotate180FlipNone => 180,
                RotateFlipType.Rotate270FlipNone => 270,
                _ => throw new ArgumentOutOfRangeException(nameof(profile))
            };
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

    // Widget-free scenes retain both edges, including when a circular bezel covers the corners.
    internal static Rectangle FitRect(Size size,bool round)
    {
        double scale=round ? Math.Min(size.Width,size.Height)/Math.Sqrt(5) : Math.Min(size.Width*.5,size.Height);
        int height=Math.Max(1,(int)Math.Floor(scale));
        return new((size.Width-2*height)/2,(size.Height-height)/2,2*height,height);
    }

    private static void Fit(Bitmap image,Bitmap background,bool round)
    {
        var box=FitRect(image.Size,round);
        using var g=Graphics.FromImage(image);
        if (box.Size!=image.Size)
        {
            // Carry the edge colours through the unused bands without a second sharp subject.
            var top=background.GetPixel(background.Width/2,4);
            var bottom=background.GetPixel(background.Width/2,background.Height-5);
            static Color Dim(Color c) => Color.FromArgb(8+c.R/4,10+c.G/4,16+c.B/4);
            using var ambient=new LinearGradientBrush(new Rectangle(Point.Empty,image.Size),Dim(top),Dim(bottom),LinearGradientMode.Vertical);
            g.FillRectangle(ambient,0,0,image.Width,image.Height);
        }
        g.InterpolationMode=InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode=PixelOffsetMode.Half;
        using var edges=new ImageAttributes();
        edges.SetWrapMode(WrapMode.TileFlipXY);
        g.DrawImage(background,box,0,0,background.Width,background.Height,GraphicsUnit.Pixel,edges);
    }

    private static void DrawBackground(Bitmap image, Bitmap background, UniversalLayout layout, bool centered)
    {
        // Only the original water block has its focal point at x=696.
        var src = layout.Source;
        if (centered) src.X = (background.Width - src.Width) / 2;
        if (layout.Scene == new Rectangle(Point.Empty, image.Size) &&
            SceneUpscale.TryDraw(image, background, src)) return;
        using var g = Graphics.FromImage(image);
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        using var edges = new ImageAttributes();
        edges.SetWrapMode(WrapMode.TileFlipXY);
        var area = new Rectangle(Point.Empty, image.Size);
        if (centered && layout.Scene != area)
        {
            // No second, magnified copy of the user's model underneath the cards.
            using var gradient = new LinearGradientBrush(area, Color.FromArgb(21,34,52),
                Color.FromArgb(8,15,27), LinearGradientMode.Vertical);
            g.FillRectangle(gradient, area);
        }
        else if (layout.Scene != area)
        {
            // Cover the long axis with the heat sink, keeping its aspect ratio.
            // At 480 x 1280 this is the original PM128 crop (42, 0, 180, 480).
            float scale = Math.Max(image.Width / 456f, image.Height / 480f);
            float w = image.Width / scale, h = image.Height / scale;
            g.ExcludeClip(layout.Scene);
            g.DrawImage(background, area, Math.Max(0, 132 - w / 2), (480 - h) / 2, w, h, GraphicsUnit.Pixel, edges);
            using var shade = new SolidBrush(Color.FromArgb(110, 0, 15, 20));
            g.FillRectangle(shade, area);
            g.ResetClip();
        }
        g.DrawImage(background, layout.Scene, src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel, edges);
    }
}
