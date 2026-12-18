using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using SceneEngine.LiveScenes;

namespace JungleScreen;

internal static class StudioWeather
{
    internal static JungleWeatherFrame Adjust(JungleWeatherFrame frame, StudioLayout layout)
    {
        if (!frame.Enabled) return frame;
        float master = Level("weatherEffects");
        if (master == 0) return default;
        float precipitation = master * Level("precipitation");
        float wet = master * Level("wetness");
        float light = Level("daylight");
        // Direction vectors stay normalized. The shader multiplies them by WindStrength.
        return frame with
        {
            Rain = frame.Rain * precipitation,
            Snow = frame.Snow * precipitation,
            Hail = frame.Hail * precipitation,
            WindStrength = frame.WindStrength * master * Level("wind"),
            Fog = frame.Fog * master * Level("fog"),
            Wetness = frame.Wetness * wet,
            Slush = frame.Slush * wet,
            SnowCover = frame.SnowCover * wet,
            IceGlaze = frame.IceGlaze * wet,
            ThunderFlash = frame.ThunderFlash * master * Level("lightning"),
            CloudCover = frame.CloudCover * master,
            Twilight = frame.Twilight * light * master,
            // Fade the master toward daytime, without a sudden night before 'off'.
            Daylight = (1 - master) + master * frame.Daylight * light
        };

        float Level(string key)
        {
            double value = layout.Value(key, 1);
            return double.IsFinite(value) ? (float)Math.Clamp(value, 0, 1) : 1;
        }
    }

    // One small cache shared by widgets, including differently sized copies.
    private sealed record Tile(Size Size, JungleWeatherReadout? Reading, Bitmap Image);
    private const int CacheCapacity = 16; // StudioCatalog's per-layout widget limit.
    private static readonly List<Tile> Tiles = new(CacheCapacity);

    internal static void Draw(Bitmap frame, Rectangle bounds, JungleWeatherReadout? readout)
    {
        if (bounds.Width < 1 || bounds.Height < 1 || bounds.Width > frame.Width || bounds.Height > frame.Height ||
            !bounds.IntersectsWith(new Rectangle(Point.Empty, frame.Size))) return;

        lock (Tiles)
        {
            using var g = Graphics.FromImage(frame);
            foreach (var tile in Tiles)
            {
                if (tile.Size != bounds.Size || tile.Reading != readout) continue;
                g.DrawImageUnscaled(tile.Image, bounds.Location);
                return;
            }

            var image = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
            try
            {
                using var canvas = Graphics.FromImage(image);
                Paint(canvas, bounds.Size, readout);
            }
            catch { image.Dispose(); throw; }
            if (Tiles.Count >= CacheCapacity)
            {
                Tiles[0].Image.Dispose();
                Tiles.RemoveAt(0);
            }
            Tiles.Add(new(bounds.Size, readout, image));
            g.DrawImageUnscaled(image, bounds.Location);
        }
    }

    private static readonly Color Ink = WidgetInk.White;
    private static readonly Color Muted = WidgetInk.Muted;

    private static void Paint(Graphics g, Size size, JungleWeatherReadout? reading)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        bool detailed = size.Width >= 248 && size.Height >= 86 && reading?.Observation != null;
        float scale = Math.Min(size.Width / (detailed ? 278f : 168f), size.Height / (detailed ? 98f : 52f));
        float w = size.Width / scale, h = size.Height / scale;
        WidgetInk.Glass(g, size);
        g.ScaleTransform(scale, scale);

        if (reading is not { } r)
        {
            WeatherGlyph.Draw(g, 9, h / 2 - 16, 32, null, null);
            Label(g, "Погода", 48, h / 2 - 8, w - 56, 14, Ink);
            Label(g, "Нет данных", 48, h / 2 + 9, w - 56, 12, Muted);
            return;
        }

        string condition = r.Condition ?? "Погода";
        string temperature = Degrees(r.Celsius) + "C";
        string age = r.AgeMinutes == 0 ? "сейчас" : $"{r.AgeMinutes} мин";
        bool old = r.AgeMinutes >= 30 || r.UpdateFailed;
        Color status = old ? WidgetInk.Amber : Muted;
        if (!detailed || r.Observation is not { } current)
        {
            WeatherGlyph.Draw(g, 6, h / 2 - 16, 32, r.Code, !r.IsNight, condition == "Мокрый снег");
            float split = Math.Min(w * .52f, 104);
            Label(g, temperature, 42, h / 2 - 1, split - 47, 21, Ink);
            Label(g, condition, split, h / 2 - 8, w - split - 6, 13, Ink);
            string tag = r.Observation == null ? "Сценарий" : r.UpdateFailed ? "Сбой · " + age : age;
            Label(g, tag, split, h / 2 + 9, w - split - 6, 11, status);
            return;
        }

        int count = Math.Min(3, current.Forecast.Count - r.FirstHour);
        float y = (h - (count > 0 ? 34 : 0)) / 2;
        float center = w * .49f;
        WeatherGlyph.Draw(g, 12, y - 26, 34, r.Code, !r.IsNight);
        Label(g, temperature, 53, y - 10, center - 61, 29, Ink);
        string source = r.UpdateFailed ? "Сбой · " + age : "Open-Meteo · " + age;
        Label(g, source, 12, y + 16, center - 18, 13, status);
        Label(g, condition, center + 5, y - 10, w - center - 15, 18, Ink);
        string wind = current.WindSpeed.ToString("0.#", CultureInfo.InvariantCulture).Replace('.', ',');
        WeatherGlyph.Wind(g, center + 5, y + 15, WidgetInk.Lilac);
        Label(g, $"{wind} м/с", center + 27, y + 16, 54, 15, Muted);
        if (current.Humidity is float humidity)
        {
            WeatherGlyph.Drop(g, center + 87, y + 16);
            Label(g, $"{humidity:0}%", center + 96, y + 16, w - center - 104, 15, Muted);
        }
        if (count < 1) return;

        using var line = new Pen(Color.FromArgb(54, Muted), 1 / scale);
        g.DrawLine(line, 11, h - 34, w - 11, h - 34);
        float cell = (w - 12) / count;
        for (int i = 0; i < count; i++)
        {
            var hour = current.Forecast[r.FirstHour + i];
            float x = 6 + (i + .5f) * cell;
            if (i > 0) g.DrawLine(line, x - cell / 2, h - 27, x - cell / 2, h - 9);
            string time = hour.Time.ToOffset(current.LocalOffset).ToString("HH:mm", CultureInfo.InvariantCulture);
            Label(g, time, x - 40, h - 18, 32, 12, Muted);
            WeatherGlyph.Draw(g, x - 6, h - 28, 19, hour.Code, hour.IsDay);
            Label(g, Degrees(hour.Celsius), x + 14, h - 18, 25, 15, Ink);
        }
    }

    private static string Degrees(float value) =>
        MathF.Round(value, MidpointRounding.AwayFromZero).ToString("0;−0;0", CultureInfo.InvariantCulture) + "°";

    private static void Label(Graphics g, string text, float x, float y, float width, float height, Color color)
    {
        using var font = new Font("Segoe UI Semibold", height, FontStyle.Regular, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip
        };
        float measured = g.MeasureString(text, font, int.MaxValue, format).Width;
        var saved = g.Save();
        g.TranslateTransform(x, y);
        float fit = Math.Min(1, width / Math.Max(1, measured));
        g.ScaleTransform(fit, Math.Max(.84f, fit));
        g.DrawString(text, font, brush, 0, 0, format);
        g.Restore(saved);
    }
}
