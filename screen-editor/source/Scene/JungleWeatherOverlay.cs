using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;

namespace JungleScreen;

internal readonly record struct JungleWeatherReadout(float Celsius, string? Condition)
{
    // Both scene presets and hover previews have no remote observation.
    internal JungleWeatherObservation? Observation { get; init; }
    internal int? Code { get; init; }
    internal bool IsNight { get; init; }
    internal bool UpdateFailed { get; init; }
    internal int AgeMinutes { get; init; }
    internal int FirstHour { get; init; }

    internal static JungleWeatherReadout FromCode(float celsius, int code) => new(celsius, code switch
    {
        0 => "Ясно",
        1 => "Малооблачно",
        2 => "Облачно",
        3 => "Пасмурно",
        45 or 48 => "Туман",
        51 or 53 or 55 => "Морось",
        56 or 57 => "Ледяная морось",
        61 or 63 => "Дождь",
        65 or 80 or 81 or 82 => "Ливень",
        66 or 67 => "Ледяной дождь",
        71 or 73 or 77 or 85 => "Снег",
        75 or 86 => "Снегопад",
        95 or 97 => "Гроза",
        96 or 99 => "Гроза с градом",
        _ => null
    }) { Code = code };

    internal string Format()
    {
        float rounded = MathF.Round(Celsius, MidpointRounding.AwayFromZero);
        string degrees = rounded.ToString("+0;−0;0", CultureInfo.InvariantCulture) + " °C";
        return Condition is null ? degrees : $"{degrees} · {Condition}";
    }
}

internal static class JungleWeatherOverlay
{
    private const int Margin = 18, Height = 30, Padding = 10, Corner = 12;
    private static readonly object DrawingGate = new();
    private static readonly Font Font = new("Segoe UI Semibold", 16, FontStyle.Regular, GraphicsUnit.Pixel);
    private static readonly SolidBrush Background = new(Color.FromArgb(128, 10, 18, 17));
    private static readonly SolidBrush Foreground = new(Color.FromArgb(238, 237, 247, 243));
    private static readonly StringFormat TextFormat = new(StringFormat.GenericTypographic)
    {
        LineAlignment = StringAlignment.Center
    };

    internal const int NotificationTop = Margin + Height + 4;

    internal static void Draw(Bitmap canvas, JungleWeatherReadout reading)
    {
        lock (DrawingGate)
        {
            using var graphics = Graphics.FromImage(canvas);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            string text = reading.Format();
            int width = (int)MathF.Ceiling(graphics.MeasureString(text, Font, int.MaxValue, TextFormat).Width) + 2 * Padding;
            int right = Margin + width;
            int bottom = Margin + Height;
            using var plate = new GraphicsPath();
            plate.AddArc(Margin, Margin, Corner, Corner, 180, 90);
            plate.AddArc(right - Corner, Margin, Corner, Corner, 270, 90);
            plate.AddArc(right - Corner, bottom - Corner, Corner, Corner, 0, 90);
            plate.AddArc(Margin, bottom - Corner, Corner, Corner, 90, 90);
            plate.CloseFigure();
            graphics.FillPath(Background, plate);
            var textBounds = new RectangleF(Margin + Padding, Margin, width - Padding, Height);
            graphics.DrawString(text, Font, Foreground, textBounds, TextFormat);
        }
    }
}
