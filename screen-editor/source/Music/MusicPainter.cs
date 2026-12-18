using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;

namespace JungleScreen;

// Render thread only. Reuse a transparent plate per widget size and cover preference,
// including for multiple copies with different positions on the same frame.
internal sealed class MusicPainter
{
    private readonly Dictionary<(Size Size, bool ShowCover), Plate> plates = new();
    private static readonly Color Light = WidgetInk.Muted;
    private readonly record struct Appearance(MusicStatus Status, MusicTrack? Track, bool Demo, int Length);
    private Appearance previous;

    internal void Clear()
    {
        foreach (var bitmap in plates.Values)
            bitmap.Dispose();
        plates.Clear();
        previous = default;
    }

    internal void Draw(Bitmap frame, Rectangle bounds, MusicSnapshot snapshot, bool demo, bool showCover = true)
    {
        if (bounds.Width < 180 || bounds.Height < 60 || bounds.Width > frame.Width || bounds.Height > frame.Height)
            return;

        double elapsed = snapshot.Timeline.At(Stopwatch.GetTimestamp(), demo);
        var appearance = new Appearance(snapshot.Status, snapshot.Track, demo, (int)snapshot.Timeline.Duration);
        var key = (bounds.Size, showCover);
        if (previous != appearance || (plates.Count >= 16 && !plates.ContainsKey(key)))
        {
            Clear();
            previous = appearance;
        }
        if (!plates.TryGetValue(key, out var plate))
        {
            plate = new Plate(bounds.Size);
            try { Paint(plate, appearance, showCover); }
            catch { plate.Dispose(); throw; }
            plates.Add(key, plate);
        }

        using var graphics = Graphics.FromImage(frame);
        plate.Draw(graphics, bounds.Location, elapsed, appearance.Length);
    }

    // Only the clock changes once a second. Avoid rebuilding the artwork, labels and
    // translucent surface of every instance on that frame.
    private sealed class Plate(Size size) : IDisposable
    {
        internal readonly Bitmap Background = new(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        internal Rectangle Rail;
        internal Rectangle ClockArea;
        internal int ClockFontSize;
        internal SolidBrush? Progress;
        private Bitmap? clock;
        private int lastSecond = -1;

        internal void Draw(Graphics target, Point origin, double elapsed, int duration)
        {
            target.DrawImageUnscaled(Background, origin);
            if (duration <= 0 || Progress is null)
                return;
            if (!ClockArea.IsEmpty)
            {
                clock ??= new Bitmap(ClockArea.Width, ClockArea.Height, PixelFormat.Format32bppPArgb);
                if (lastSecond != (int)elapsed)
                {
                    using var g = Graphics.FromImage(clock);
                    g.Clear(Color.Transparent);
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    using var font = new Font("Segoe UI", ClockFontSize, FontStyle.Regular, GraphicsUnit.Pixel);
                    using var light = new SolidBrush(Light);
                    using var format = new StringFormat(StringFormatFlags.NoWrap)
                        { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
                    string text = Clock((int)elapsed) + " / " + Clock(duration);
                    g.DrawString(text, font, light, new Rectangle(Point.Empty, clock.Size), format);
                    lastSecond = (int)elapsed;
                }
                target.DrawImageUnscaled(clock, origin.X + ClockArea.X, origin.Y + ClockArea.Y);
            }
            int progress = (int)Math.Round(Rail.Width * Math.Min(1, elapsed / duration));
            if (progress > 0)
            {
                int x = origin.X + Rail.X, y = origin.Y + Rail.Y;
                target.FillRectangle(Progress, x, y + 1, progress, Rail.Height - 2);
                if (progress > 2)
                    target.FillRectangle(Progress, x + 1, y, progress - 2, Rail.Height);
            }
        }

        public void Dispose()
        {
            Progress?.Dispose();
            clock?.Dispose();
            Background.Dispose();
        }
    }

    private static void Paint(Plate plate, Appearance view, bool showCover)
    {
        var bitmap = plate.Background;
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        int w = bitmap.Width, h = bitmap.Height;
        bool stacked = showCover && h >= 174 && w < h * 1.55;
        float scale = stacked ? Math.Clamp(Math.Min(w / 210f, h / 260f), .8f, 2f)
                              : Math.Clamp(Math.Min(w / 368f, h / 116f), .55f, 2.5f);
        int Px(float n) => (int)MathF.Round(n * scale);
        int padding = Px(stacked ? 10 : 16);
        int side = stacked ? Math.Min(w - padding * 2, h - Px(110))
                           : Math.Min(h - 2 * padding, Px(86));
        int coverX = stacked ? (w - side) / 2 : padding;
        int coverY = stacked ? (h - side - Px(92)) / 2 : (h - side) / 2;
        int left = stacked || !showCover ? padding : coverX + side + Px(18);
        int right = w - padding;
        int top = stacked ? coverY + side + Px(3) : (h - Math.Min(h, Px(138))) / 2;
        int bottom = stacked ? top + Px(95) : h - top;
        bool detailed = stacked || (h >= 132 && bottom - top >= Px(110));
        bool paused = view.Status == MusicStatus.Paused;
        bool active = view.Track is not null;
        bool timeline = active && view.Length > 0;
        Color accent = paused ? WidgetInk.Amber : WidgetInk.Lilac;
        WidgetInk.Glass(g, bitmap.Size);

        if (showCover)
        {
            using var mask = WidgetInk.Rounded(coverX, coverY, side, side, Math.Min(side / 5, Px(14)));
            var state = g.Save();
            g.SetClip(mask);
            g.TranslateTransform(coverX, coverY);
            g.ScaleTransform(side / 100f, side / 100f);
            if (view.Track?.Cover is { } artwork)
                DrawCover(g, artwork);
            else if (active && view.Demo)
                DrawDemo(g);
            else
                DrawRecord(g);
            g.Restore(state);
            using var edge = new Pen(Color.FromArgb(42, Color.White));
            g.DrawPath(edge, mask);
        }

        string title = view.Track is { } track
            ? track.Title.Length > 0 ? track.Title : "Без названия"
            : view.Status == MusicStatus.Unavailable ? "Недоступно" : "Нет трека";
        string artist = view.Track?.Artist ??
            (view.Status == MusicStatus.Unavailable ? "Служба Windows" : "Откройте плеер");

        using var white = new SolidBrush(WidgetInk.White);
        using var light = new SolidBrush(Light);
        using var stateColor = new SolidBrush(accent);
        using var titleFont = new Font("Segoe UI Semibold", Math.Max(15, Px(stacked ? 21 : 27)), FontStyle.Regular, GraphicsUnit.Pixel);
        using var artistFont = new Font("Segoe UI", Math.Max(13, Px(stacked ? 17 : 21)), FontStyle.Regular, GraphicsUnit.Pixel);
        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            FormatFlags = StringFormatFlags.NoWrap,
            Trimming = StringTrimming.EllipsisCharacter,
            LineAlignment = StringAlignment.Center,
            HotkeyPrefix = HotkeyPrefix.None
        };
        int start = top;
        int end = bottom;
        int width = right - left;
        if (active && detailed)
        {
            using var small = new Font("Segoe UI Semibold", Px(14), FontStyle.Regular, GraphicsUnit.Pixel);
            using var time = new Font("Segoe UI", Px(14), FontStyle.Regular, GraphicsUnit.Pixel);
            int headerY = top + Px(stacked ? 13 : 20);
            DrawStatus(g, left, headerY, scale * .48f, paused, stateColor);
            string label = paused ? "Пауза" : "Играет";
            g.DrawString(label, small, stateColor, new Rectangle(left + Px(22), headerY - Px(11), Px(56), Px(22)), format);
            if (timeline)
            {
                string longest = Clock(view.Length) + " / " + Clock(view.Length);
                if (g.MeasureString(longest, time).Width < width - Px(80))
                {
                    plate.ClockArea = new Rectangle(left + Px(80), headerY - Px(11), width - Px(80), Px(22));
                    plate.ClockFontSize = Px(14);
                }
            }
            start = headerY + Px(10);
        }
        else if (active)
        {
            DrawStatus(g, right - Px(39), h / 2, scale, paused, stateColor);
            width -= Px(52);
        }
        if (timeline)
        {
            int thickness = Math.Max(3, Px(3));
            int y = bottom - (stacked ? Px(9) : padding) - thickness;
            using var rail = new SolidBrush(Color.FromArgb(52, WidgetInk.Muted));
            using var bar = WidgetInk.Rounded(left, y, width, thickness, thickness / 2f);
            g.FillPath(rail, bar);
            plate.Rail = new Rectangle(left, y, width, thickness);
            plate.Progress = new SolidBrush(accent);
            end = y;
            if (!detailed) start += Px(6);
        }

        format.Alignment = stacked ? StringAlignment.Center : StringAlignment.Near;
        int artistLine = artist.Length > 0 ? (int)MathF.Ceiling(artistFont.Size * 1.4f) : 0;
        int titleLine = (int)MathF.Ceiling(titleFont.Size * 1.4f);
        int center = (start + end - artistLine) / 2;
        g.DrawString(title, titleFont, white, new Rectangle(left, center - titleLine / 2, width, titleLine), format);
        if (artistLine > 0)
            g.DrawString(artist, artistFont, light, new Rectangle(left, center + titleLine / 2, width, artistLine), format);
    }

    private static string Clock(int seconds) => seconds >= 3600
        ? string.Create(CultureInfo.InvariantCulture, $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}")
        : string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");

    private static void DrawStatus(Graphics g, int x, int center, float scale, bool paused, Brush brush)
    {
        for (int i = 0; i < (paused ? 2 : 3); i++)
        {
            float height = scale * (paused ? 27 : 16 + 9 * i);
            float width = scale * (paused ? 8 : 6);
            float offset = scale * (paused ? 6 + 13 * i : 13 * i);
            float top = paused ? center - height / 2 : center + 17 * scale - height;
            using var bar = WidgetInk.Rounded(x + offset, top, width, height, scale * 1.6f);
            g.FillPath(brush, bar);
        }
    }

    private static void DrawCover(Graphics g, MusicCover cover)
    {
        const int size = MusicCover.Side;
        using var bitmap = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, bitmap.PixelFormat);
        try { Marshal.Copy(cover.Pixels, 0, data.Scan0, size * size * 4); }
        finally { bitmap.UnlockBits(data); }
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(bitmap, 0, 0, 100, 100);
    }

    private static void DrawRecord(Graphics g)
    {
        using var tile = new LinearGradientBrush(new Point(0, 0), new Point(100, 100),
            Color.FromArgb(120, 110, 150), Color.FromArgb(44, 44, 62));
        using var vinyl = new SolidBrush(Color.FromArgb(22, 23, 31));
        using var label = new SolidBrush(WidgetInk.Lilac);
        using var groove = new Pen(Color.FromArgb(76, 195, 190, 225), 1.4f);
        g.FillRectangle(tile, 0, 0, 100, 100);
        g.FillEllipse(vinyl, 9, 9, 82, 82);
        for (int r = 23; r < 40; r += 5)
        {
            g.DrawArc(groove, 50 - r, 50 - r, r * 2, r * 2, 180, 82);
            g.DrawArc(groove, 50 - r, 50 - r, r * 2, r * 2, 0, 82);
        }
        g.FillEllipse(label, 32, 32, 36, 36);
        g.FillEllipse(vinyl, 46, 46, 8, 8);
    }

    private static void DrawDemo(Graphics g)
    {
        using var sky = new LinearGradientBrush(new Point(0, 0), new Point(0, 71),
            Color.FromArgb(77, 74, 120), Color.FromArgb(255, 153, 93));
        using var sun = new SolidBrush(Color.FromArgb(255, 224, 154));
        using var ridge = new SolidBrush(Color.FromArgb(147, 80, 95));
        using var shore = new SolidBrush(Color.FromArgb(35, 67, 82));
        using var lake = new LinearGradientBrush(new Point(0, 62), new Point(0, 100),
            Color.FromArgb(255, 169, 104), Color.FromArgb(52, 127, 128));
        using var land = new SolidBrush(Color.FromArgb(9, 44, 49));
        g.FillRectangle(sky, 0, 0, 100, 100);
        g.FillEllipse(sun, 38, 17, 44, 44);
        g.FillPolygon(ridge, new Point[] { new(0,35), new(15,27), new(45,53), new(56,44), new(74,54), new(100,28), new(100,66), new(0,66) });
        g.FillPolygon(shore, new Point[] { new(0,36), new(23,42), new(38,54), new(55,60), new(77,56), new(100,40), new(100,66), new(0,66) });
        g.FillRectangle(lake, 0, 65, 100, 35);
        for (int i = 0; i < 8; i++)
            g.FillRectangle(sun, 46 + i + i % 3 * 3, 65 + i * 3, 26 - i * 3, 1.3f);
        g.FillPolygon(land, new Point[] { new(0,56), new(42,73), new(10,76), new(66,94), new(100,80), new(100,100), new(0,100) });
        g.FillPolygon(land, new Point[] { new(100,49), new(70,71), new(100,68) });
        for (int i = 0; i < 10; i++)
        {
            int x = i * 3, h = 16 + i + i % 3 * 8;
            g.FillPolygon(land, new Point[] { new(x, h), new(x - 6, 62 + i), new(x + 7, 62 + i) });
        }
    }
}
