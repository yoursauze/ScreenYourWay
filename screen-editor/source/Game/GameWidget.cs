using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;

namespace JungleScreen;

// Render-thread only. Multiple widgets share one capture and one cached plate per size.
internal sealed class GameWidget : IDisposable
{
    private readonly Dictionary<Size, Bitmap> plates = new();
    private GameReading painted;
    private readonly List<(long Timestamp, int Fps)> history = new(24);
    private static readonly long SpanTicks = Stopwatch.Frequency * 10;

    internal void Draw(Bitmap frame, Rectangle bounds, GameReading reading)
    {
        if (bounds.Width < 140 || bounds.Height < 48 || bounds.Width > 960 || bounds.Height > 480 ||
            !bounds.IntersectsWith(new Rectangle(Point.Empty, frame.Size))) return;

        if (painted != reading)
        {
            Observe(reading);
            ClearPlates();
            painted = reading;
        }
        if (!plates.TryGetValue(bounds.Size, out var plate))
        {
            if (plates.Count >= 16) ClearPlates();
            plate = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
            plates.Add(bounds.Size, plate);
            Paint(plate, reading);
        }
        using var graphics = Graphics.FromImage(frame);
        graphics.DrawImageUnscaled(plate, bounds.Location);
    }

    // Last is the timestamp of a displayed frame. A second widget or an extra preview
    // of the same sample must not double its weight in the chart.
    private void Observe(GameReading reading)
    {
        if (reading.Signal != GameSignal.Live || reading.Fps is not int fps || reading.Last <= 0)
        {
            history.Clear();
            return;
        }
        if (reading.Name != painted.Name || reading.Last < painted.Last ||
            reading.Last - painted.Last > GameFrames.Freshness)
            history.Clear();
        if (history.Count > 0 && history[^1].Timestamp == reading.Last)
        {
            history[^1] = (reading.Last, fps);
            return;
        }
        while (history.Count > 0 &&
            (history.Count >= 24 || reading.Last - history[0].Timestamp > SpanTicks))
            history.RemoveAt(0);
        history.Add((reading.Last, fps));
    }

    private void DrawChart(Graphics g, RectangleF area, Color color, float scale)
    {
        float maximum = Math.Max(1, history.Max(s => s.Fps));
        float low = Math.Max(0, MathF.Min(history.Min(s => s.Fps), maximum * .7f) - .04f * maximum);
        float high = maximum * 1.08f;
        long duration = Math.Max(1, history[^1].Timestamp - history[0].Timestamp);
        var points = new PointF[history.Count];
        for (int i = 0; i < history.Count; i++)
        {
            var point = history[i];
            points[i] = new(
                area.Left + area.Width * (point.Timestamp - history[0].Timestamp) / duration,
                area.Bottom - area.Height * (point.Fps - low) / (high - low));
        }
        using var wash = new LinearGradientBrush(area, Color.FromArgb(72, color), Color.FromArgb(0, color), 90);
        using var areaPath = new GraphicsPath();
        areaPath.AddLines(points);
        areaPath.AddLine(area.Right, area.Bottom, area.Left, area.Bottom);
        areaPath.CloseFigure();
        g.FillPath(wash, areaPath);
        using var line = new Pen(color, 1.8f * scale) { LineJoin = LineJoin.Round, StartCap = LineCap.Round };
        g.DrawLines(line, points);
        using var dot = new SolidBrush(color);
        g.FillEllipse(dot, points[^1].X - 2 * scale, points[^1].Y - 2 * scale, 4 * scale, 4 * scale);
    }

    private void Paint(Bitmap plate, GameReading reading)
    {
        using var g = Graphics.FromImage(plate);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        float w = plate.Width, h = plate.Height;
        bool stacked = h > w * .64f;
        float scale = stacked ? MathF.Min(w / 150, h / 132) : MathF.Min(w / 222, h / 72);
        float pad = 12 * scale;
        WidgetInk.Glass(g, plate.Size);
        using var divider = new Pen(Color.FromArgb(52, WidgetInk.Muted), 1);

        string label = reading.Signal switch
        {
            GameSignal.Demo => "Демо",
            GameSignal.Measuring => "Замер",
            GameSignal.Live => "В игре",
            GameSignal.Paused => "Пауза",
            GameSignal.Missing => "Нет модуля",
            GameSignal.Denied => "Нет прав",
            GameSignal.Unavailable => "Нет данных",
            _ => "Поиск"
        };
        Color accent = reading.Signal switch
        {
            GameSignal.Live => Color.FromArgb(146, 227, 195),
            GameSignal.Missing or GameSignal.Denied => WidgetInk.Amber,
            GameSignal.Demo => WidgetInk.Lilac,
            _ => WidgetInk.Muted
        };
        using var accentInk = new SolidBrush(accent);
        using var white = new SolidBrush(WidgetInk.White);
        using var unit = new SolidBrush(WidgetInk.Muted);

        float split = stacked ? h * .45f : w - 84 * scale;
        if (stacked) g.DrawLine(divider, pad, split, w - pad, split);
        else g.DrawLine(divider, split, pad, split, h - pad);

        float titleWidth = (stacked ? w : split) - 2 * pad;
        bool chart = !stacked && w >= 248 && h >= 86 && history.Count >= 3;
        float mid = (stacked ? split : h) / 2 - (chart ? 10 * scale : 0);
        float labelY = mid - 12 * scale;
        float iconWidth = titleWidth >= 110 * scale && scale >= .84f ? 26 * scale : 0;
        if (iconWidth > 0) Controller(g, pad, labelY, scale, accent);
        Text(g, label, accentInk, 14 * scale, pad + iconWidth, labelY, titleWidth - iconWidth, false);
        Text(g, reading.Name ?? "Ждём игру", white, 19 * scale, pad, mid + 10 * scale, titleWidth, false);
        if (chart) DrawChart(g, new(pad, mid + 24 * scale, titleWidth, 14 * scale), accent, scale);

        float valueLeft = stacked ? 0 : split;
        float valueWidth = w - valueLeft;
        float valueMid = stacked ? (h + split) / 2 : h / 2;
        string number = reading.Fps?.ToString(CultureInfo.InvariantCulture) ?? "—";
        Text(g, number, reading.Fps != null ? white : unit, 34 * scale,
            valueLeft + 6 * scale, valueMid - 9 * scale, valueWidth - 12 * scale, true);
        Text(g, "FPS", reading.Signal == GameSignal.Live ? accentInk : unit, 14 * scale,
            valueLeft, valueMid + 16 * scale, valueWidth, true);
    }

    private static void Text(Graphics g, string value, Brush brush, float size, float x, float y,
        float width, bool centered)
    {
        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            FormatFlags = StringFormatFlags.NoWrap,
            Trimming = StringTrimming.EllipsisCharacter,
            Alignment = centered ? StringAlignment.Center : StringAlignment.Near,
            LineAlignment = StringAlignment.Center
        };
        using var font = new Font("Segoe UI Semibold", Math.Max(11, size), FontStyle.Regular, GraphicsUnit.Pixel);
        float measured = g.MeasureString(value, font, PointF.Empty, format).Width;
        float factor = Math.Clamp((width - 1) / Math.Max(1, measured), centered ? .5f : .78f, 1);
        using var smaller = factor < 1
            ? new Font(font.FontFamily, Math.Max(9, font.Size * factor), font.Style, GraphicsUnit.Pixel) : null;
        float height = font.Size * 1.65f;
        g.DrawString(value, smaller ?? font, brush, new RectangleF(x, y - height / 2, width, height), format);
    }

    private static void Controller(Graphics g, float x, float y, float s, Color accent)
    {
        var state = g.Save();
        g.TranslateTransform(x, y);
        g.ScaleTransform(s, s);
        using var stroke = new Pen(accent, 1.7f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var pad = new GraphicsPath();
        pad.AddBezier(1, 3, 2, -4, 3, -6, 6, -6);
        pad.AddLine(6, -6, 14, -6);
        pad.AddBezier(14, -6, 17, -6, 18, -4, 19, 3);
        pad.AddBezier(19, 3, 20, 7, 17, 7, 14, 3);
        pad.AddLine(14, 3, 6, 3);
        pad.AddBezier(6, 3, 3, 7, 0, 7, 1, 3);
        g.DrawPath(stroke, pad);
        g.DrawLine(stroke, 4.5f, -1.5f, 8, -1.5f);
        g.DrawLine(stroke, 6.25f, -3.25f, 6.25f, .25f);
        g.DrawLine(stroke, 12.5f, -.5f, 12.6f, -.5f);
        g.DrawLine(stroke, 15, -2.7f, 15.1f, -2.7f);
        g.Restore(state);
    }

    internal void Clear()
    {
        ClearPlates();
        history.Clear();
        painted = default;
    }

    private void ClearPlates()
    {
        foreach (var plate in plates.Values) plate.Dispose();
        plates.Clear();
    }

    public void Dispose() => Clear();
}
