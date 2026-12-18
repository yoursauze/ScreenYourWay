using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Drawing.Imaging;
using System.Globalization;

namespace JungleScreen;

internal readonly record struct JungleCpuReadout(float? Celsius, float? FrequencyMhz, float? LoadPercent)
{
    internal JungleCpuReadout Rounded()
    {
        float? frequency = RoundTo(FrequencyMhz, 10);
        return new(
            RoundTo(Celsius, 1),
            frequency is > 0 ? frequency : null,
            RoundTo(LoadPercent is >= 0 and <= 100 ? LoadPercent : null, 1));
    }

    private static float? RoundTo(float? reading, float step)
    {
        if (reading is not float value || !float.IsFinite(value))
            return null;
        float rounded = step * MathF.Round(value / step, MidpointRounding.AwayFromZero);
        return rounded == 0 ? 0 : rounded;
    }
}

// Shared by the renderers, including the transparent cached layers used by the physical panels.
// Create the brushes per paint. GDI+ objects themselves must not cross render threads.
internal static class WidgetInk
{
    internal static readonly Color White = Color.FromArgb(251, 251, 253);
    internal static readonly Color Muted = Color.FromArgb(208, 209, 219);
    internal static readonly Color Lilac = Color.FromArgb(194, 177, 255);
    internal static readonly Color Amber = Color.FromArgb(255, 202, 143);

    internal static GraphicsPath Rounded(float x, float y, float width, float height, float radius)
    {
        var path = new GraphicsPath();
        float d = MathF.Min(2 * radius, MathF.Min(width, height));
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + width - d, y, d, d, 270, 90);
        path.AddArc(x + width - d, y + height - d, d, d, 0, 90);
        path.AddArc(x, y + height - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static void Glass(Graphics g, Size size)
    {
        float w = size.Width - 1, h = size.Height - 1;
        if (w <= 1 || h <= 1) return;
        using var shape = Rounded(.5f, .5f, w, h, Math.Clamp(h * .17f, 9, 24));
        var bounds = new RectangleF(0, 0, w + 1, h + 1);
        using var fill = new LinearGradientBrush(bounds,
            Color.FromArgb(217, 40, 41, 47), Color.FromArgb(220, 14, 15, 20), 68f);
        using var edge = new LinearGradientBrush(bounds, Color.FromArgb(100, 243, 244, 255),
            Color.FromArgb(35, 217, 217, 232), 78f);
        using var pen = new Pen(edge, 1);
        g.FillPath(fill, shape);
        g.DrawPath(pen, shape);
    }
}

internal static class JungleTemperatureOverlay
{
    private const int Width = 174, Height = 48, Margin = 18, Gap = 8;
    private readonly record struct Appearance(string Kind, Size Size, string Value, string? Caption);
    private sealed record Plate(Appearance Key, Bitmap Surface);
    private static readonly List<Plate> Plates = new(16);

    internal static int Top(int canvasHeight) => canvasHeight - Margin - (3 * Height + 2 * Gap);

    internal static void Draw(Bitmap canvas, JungleCpuReadout reading)
    {
        int y = Top(canvas.Height);
        var cpu = new JungleReading(reading.Celsius, reading.FrequencyMhz, reading.LoadPercent, "");
        DrawAt("cpu", y);
        DrawAt("freq", y + Height + Gap);
        DrawAt("load", y + 2 * (Height + Gap));

        void DrawAt(string kind, int top) => DrawWidget(canvas, new(Margin, top, Width, Height),
            new(kind, kind, Margin, top, Width, Height), cpu);
    }

    internal static void DrawWidget(Bitmap canvas, Rectangle bounds, StudioWidget widget, JungleReading reading)
    {
        if (bounds.Width < 2 || bounds.Height < 2 || bounds.Width > canvas.Width || bounds.Height > canvas.Height) return;
        var cpu = new JungleCpuReadout(reading.Celsius, reading.FrequencyMhz, reading.LoadPercent).Rounded();
        string value = widget.Kind switch
        {
            "cpu" => Format(cpu.Celsius),
            "freq" => Format(cpu.FrequencyMhz / 1000, "0.00"),
            "load" => Format(cpu.LoadPercent),
            "clock" => DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture),
            _ => CustomText(widget, reading)
        };
        var key = new Appearance(widget.Kind, bounds.Size, value, widget.Signal != null ? widget.Text : null);
        // Keep a bounded set of recent appearances and reuse their outlines
        // while the reading is stable. A moving widget does not need to be painted again.
        lock (Plates)
        {
            using var target = Graphics.FromImage(canvas);
            foreach (var existing in Plates)
            {
                if (existing.Key != key) continue;
                target.DrawImageUnscaled(existing.Surface, bounds.Location);
                return;
            }

            var surface = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
            try
            {
                using var g = Graphics.FromImage(surface);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                if (widget.Kind == "clock" || (widget.Kind == "cpu" && bounds.Width < 2 * bounds.Height))
                    FloatingText(g, key);
                else
                {
                    WidgetInk.Glass(g, bounds.Size);
                    if (widget.Kind == "text") Text(g, key);
                    else Compact(g, key);
                }
            }
            catch { surface.Dispose(); throw; }
            if (Plates.Count >= 16)
            {
                Plates[0].Surface.Dispose();
                Plates.RemoveAt(0);
            }
            Plates.Add(new(key, surface));
            target.DrawImageUnscaled(surface, bounds.Location);
        }
    }

    private static string CustomText(StudioWidget widget, JungleReading reading)
    {
        if (widget.Signal == null) return widget.Text ?? "";
        string unit = widget.Signal switch { "cpu.temp" => " °C", "cpu.freq" => " GHz", "cpu.load" => "%", _ => "" };
        var value = StudioCatalog.Signal(widget.Signal, reading)?.ToString(widget.Format ?? "0", CultureInfo.InvariantCulture);
        return $"{value ?? "—"}{unit}";
    }

    private static void FloatingText(Graphics g, Appearance key)
    {
        float w = key.Size.Width, h = key.Size.Height;
        bool clock = key.Kind == "clock";
        float scale = clock ? MathF.Min(w / 184, h / 76) : MathF.Min(w / 234, h / 150);
        float cx = w / 2, cy = h / 2;
        float rx = scale * (clock ? 92 : 117), ry = scale * (clock ? 38 : 75);
        using var ellipse = new GraphicsPath();
        ellipse.AddEllipse(cx - rx, cy - ry, rx * 2, ry * 2);
        using var shade = new PathGradientBrush(ellipse)
        {
            CenterColor = Color.FromArgb(clock ? 119 : 165, 12, 12, 17),
            SurroundColors = [Color.FromArgb(0, 12, 12, 17)],
            FocusScales = new PointF(.35f, .3f)
        };
        g.FillPath(shade, ellipse);
        g.TranslateTransform(cx, cy);
        g.ScaleTransform(scale, scale);
        if (clock)
        {
            Outlined(g, key.Value, FontStyle.Regular, 0, 0, 154, 40, WidgetInk.White);
            return;
        }
        bool missing = key.Value == "—";
        var value = Outlined(g, key.Value, FontStyle.Bold, missing ? 0 : -5, -15,
            149, missing ? 9 : 79, WidgetInk.White);
        if (!missing)
        {
            // Degree circle follows the cap line of the digits, without displacing their optical center.
            float x = value.Right + 21, y = value.Top + 10;
            using var shadow = new Pen(Color.FromArgb(85, 10, 10, 15), 10);
            using var ring = new Pen(WidgetInk.White, 7);
            g.DrawEllipse(shadow, x - 10, y - 9, 20, 20);
            g.DrawEllipse(ring, x - 10, y - 10, 20, 20);
        }
        Outlined(g, "CPU", FontStyle.Bold, 0, 46, 75, 21, Color.FromArgb(225, 225, 232));
    }

    private static RectangleF Outlined(Graphics g, string value, FontStyle weight,
        float cx, float cy, float maxWidth, float maxHeight, Color color)
    {
        using var family = new FontFamily("Segoe UI");
        using var letters = new GraphicsPath();
        using var format = StringFormat.GenericTypographic;
        letters.AddString(value, family, (int)weight, 110, PointF.Empty, format);
        var ink = letters.GetBounds();
        float factor = MathF.Min(maxWidth / ink.Width, maxHeight / ink.Height);
        using var position = new Matrix(factor, 0, 0, factor,
            cx - (ink.Left + ink.Width / 2) * factor, cy - (ink.Top + ink.Height / 2) * factor);
        letters.Transform(position);
        using var fill = new SolidBrush(color);
        using var shadow = new Pen(Color.FromArgb(15, 7, 7, 11)) { LineJoin = LineJoin.Round };
        var state = g.Save();
        g.TranslateTransform(0, 1.6f);
        for (int i = 14; i >= 2; i -= 2)
        {
            shadow.Width = i;
            g.DrawPath(shadow, letters);
        }
        g.Restore(state);
        g.FillPath(fill, letters);
        return letters.GetBounds();
    }

    private static void Text(Graphics g, Appearance key)
    {
        float w = key.Size.Width, h = key.Size.Height;
        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter
        };
        using var sample = new Font("Segoe UI Semibold", 32, FontStyle.Regular, GraphicsUnit.Pixel);
        float Fit(string text) => 32 * (w - 20) /
            Math.Max(1, g.MeasureString(text, sample, PointF.Empty, format).Width);
        string line = string.IsNullOrWhiteSpace(key.Caption) ? key.Value : $"{key.Caption} {key.Value}";
        using var ink = new SolidBrush(WidgetInk.White);
        float fit = Fit(line);
        if (!string.IsNullOrWhiteSpace(key.Caption) && fit < Math.Min(18, h * .39f))
        {
            // Reserve a separate row for the reading so a long caption cannot hide a sensor.
            float captionHeight = h * .45f;
            using var caption = new Font("Segoe UI", Math.Clamp(h * .29f, 10, 48), FontStyle.Regular, GraphicsUnit.Pixel);
            using var muted = new SolidBrush(WidgetInk.Muted);
            using var value = new Font(sample.FontFamily, Math.Clamp(Math.Min(h * .37f, Fit(key.Value)), 10, 120),
                FontStyle.Regular, GraphicsUnit.Pixel);
            g.DrawString(key.Caption, caption, muted, new RectangleF(8, 1, w - 16, captionHeight), format);
            g.DrawString(key.Value, value, ink, new RectangleF(8, captionHeight - 1, w - 16, h - captionHeight), format);
            return;
        }
        float size = Math.Clamp(Math.Min(h * .54f, fit), 12, 160);
        using var font = new Font(sample.FontFamily, size, FontStyle.Regular, GraphicsUnit.Pixel);
        g.DrawString(line, font, ink, new RectangleF(8, 0, w - 16, h), format);
    }

    private static void Compact(Graphics g, Appearance key)
    {
        float w = key.Size.Width, h = key.Size.Height;
        float scale = MathF.Min(w / Width, h / Height);
        g.TranslateTransform(0, h / 2);
        g.ScaleTransform(scale, scale);
        float right = w / scale - 13;
        (string title, string unit) = key.Kind switch
        {
            "cpu" => ("CPU", "°C"),
            "freq" => ("FREQ", "GHz"),
            _ => ("LOAD", "%")
        };
        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap
        };
        using var label = new Font("Segoe UI Semibold", 14, FontStyle.Regular, GraphicsUnit.Pixel);
        using var value = new Font("Segoe UI Semibold", 28, FontStyle.Regular, GraphicsUnit.Pixel);
        using var light = new SolidBrush(WidgetInk.Muted);
        using var ink = new SolidBrush(WidgetInk.White);
        g.DrawString(title, label, light, 13, 0, format);
        format.Alignment = StringAlignment.Far;
        g.DrawString(unit, label, light, right, 4, format);
        right -= g.MeasureString(unit, label, PointF.Empty, format).Width + 5;
        float left = 20 + g.MeasureString(title, label, PointF.Empty, format).Width;
        float measured = g.MeasureString(key.Value, value, PointF.Empty, format).Width;
        g.TranslateTransform(right, 0);
        float fit = Math.Min(1, (right - left) / Math.Max(1, measured));
        g.ScaleTransform(fit, fit);
        g.DrawString(key.Value, value, ink, 0, -1, format);
    }

    private static string Format(float? value, string format = "0") =>
        value?.ToString(format, CultureInfo.InvariantCulture) ?? "—";
}
