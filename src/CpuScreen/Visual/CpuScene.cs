using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using CpuScreen.Telemetry;

namespace CpuScreen.Visual;

internal sealed partial class CpuScene : IDisposable
{
    private static readonly Color CanvasColor = Color.FromArgb(11, 18, 19);
    private static readonly Color Cool = Color.FromArgb(110, 228, 198);
    private static readonly Color Hot = Color.FromArgb(255, 157, 101);

    private readonly SolidBrush _ink = new(Color.FromArgb(235, 244, 240));
    private readonly SolidBrush _label = new(Color.FromArgb(162, 185, 176));
    private readonly SolidBrush _track = new(Color.FromArgb(56, 70, 65));
    private readonly SolidBrush _accent = new(Cool);
    private readonly Pen _light = new(Cool);
    private readonly Pen _reflection = new(Cool);
    private readonly PointF[] _wave = new PointF[17];
    private readonly GraphicsPath _meniscus = new();
    private readonly StringFormat _type = new(StringFormat.GenericTypographic);
    private Bitmap? _background;
    private GraphicsPath? _waterClip;
    private Font? _labelFont;
    private Font? _temperatureFont;
    private Font? _loadFont;
    private SceneLayout _layout;
    private Size _size;
    private bool _round;
    private bool _disposed;
    private int? _temperature;
    private int? _load;
    private string _temperatureText = "— °C";
    private string _loadText = "— %";

    public void Render(Graphics graphics, Size size, CpuReading reading, double seconds, bool round = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (size.Width < 1 || size.Height < 1)
            return;

        if (_background is null || _size != size || _round != round)
            Prepare(size, round);

        var state = graphics.Save();
        try
        {
            graphics.DrawImage(_background!, new Rectangle(Point.Empty, size), 0, 0, size.Width, size.Height, GraphicsUnit.Pixel);
            if (size.Width < 16 || size.Height < 16)
                return;

            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var temperature = Bounded(reading.TemperatureC, -99, 199);
            var load = Bounded(reading.LoadPercent, 0, 100);
            if (temperature != _temperature)
            {
                _temperature = temperature;
                _temperatureText = Format(temperature, "°C");
            }
            if (load != _load)
            {
                _load = load;
                _loadText = Format(load, "%");
            }

            float heat = (float)Math.Clamp(((temperature ?? 41) - 48) / 42, 0, 1);
            Color accent = Mix(Cool, Hot, heat);
            DrawCoolant(graphics, Math.Max(0, double.IsFinite(seconds) ? seconds : 0), (float)((load ?? 12) / 100), accent);
            DrawReadings(graphics, accent);
        }
        finally
        {
            graphics.Restore(state);
        }
    }

    private void Prepare(Size size, bool round)
    {
        ReleaseSizeResources();
        _size = size;
        _round = round;
        _layout = SceneLayout.Create(size, round);
        var background = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        _background = background;

        using var graphics = Graphics.FromImage(background);
        graphics.Clear(CanvasColor);
        if (size.Width < 16 || size.Height < 16)
            return;

        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var chamber = _layout.Chamber;
        _waterClip = Rounded(chamber, chamber.Width * .105f);
        _labelFont = new Font("Segoe UI", Math.Max(8, _layout.LabelSize), FontStyle.Regular, GraphicsUnit.Pixel);
        _temperatureFont = new Font("Segoe UI", Math.Max(13, _layout.TemperatureSize), FontStyle.Bold, GraphicsUnit.Pixel);
        _loadFont = new Font("Segoe UI", Math.Max(11, _layout.LoadSize), FontStyle.Bold, GraphicsUnit.Pixel);

        if (round)
        {
            graphics.Clear(Color.Black);
            using var circle = new GraphicsPath();
            float diameter = Math.Min(size.Width, size.Height);
            circle.AddEllipse((size.Width - diameter) / 2, (size.Height - diameter) / 2, diameter, diameter);
            graphics.SetClip(circle);
        }

        DrawBoard(graphics, size, _layout.Block, round);
        DrawWaterBlock(graphics, _layout.Block, chamber);
    }

    private void DrawCoolant(Graphics graphics, double seconds, float load, Color accent)
    {
        RectangleF chamber = _layout.Chamber;
        float width = chamber.Width;
        float height = chamber.Height;
        GraphicsState state = graphics.Save();
        try
        {
            graphics.SetClip(_waterClip!, CombineMode.Intersect);
            _accent.Color = Color.FromArgb(22, accent);
            graphics.FillRectangle(_accent, chamber);
            _light.Width = Math.Max(.7f, width * .0032f);
            _reflection.Width = Math.Max(1f, width * .008f);

            for (int wave = 0; wave < 5; wave++)
            {
                float depth = .205f + wave * .144f;
                for (int index = 0; index < _wave.Length; index++)
                {
                    float x = index / (float)(_wave.Length - 1);
                    double phase = seconds * (wave % 2 == 0 ? 1.12 : -.86) + wave * 1.71;
                    var displacement = (float)(Math.Sin(x * 7.3 + phase) * (.023 + .025 * load)
                        + Math.Sin(x * 13.2 - phase * 1.25) * .013);
                    _wave[index] = new PointF(chamber.X + x * width, chamber.Y + (depth + displacement) * height);
                }

                if (wave == 0)
                {
                    _meniscus.Reset();
                    _meniscus.AddCurve(_wave, .36f);
                    _meniscus.AddLine(_wave[^1], new PointF(chamber.Right, chamber.Top));
                    _meniscus.AddLine(chamber.Right, chamber.Top, chamber.Left, chamber.Top);
                    _meniscus.CloseFigure();
                    _accent.Color = Color.FromArgb(32, CanvasColor);
                    graphics.FillPath(_accent, _meniscus);
                }

                _reflection.Color = Color.FromArgb(wave == 0 ? 35 : 21, accent);
                _light.Color = Color.FromArgb(wave == 0 ? 145 : 78, accent);
                graphics.DrawCurve(_reflection, _wave, .36f);
                graphics.DrawCurve(_light, _wave, .36f);
            }

            for (int index = 0; index < 8; index++)
            {
                double life = seconds * (.09 + index * .007) + index * .371;
                float progress = (float)(life - Math.Floor(life));
                int alpha = (int)(Math.Min(Math.Min(progress * 7, (1 - progress) * 7), 1) * (92 + 35 * load));
                float x = chamber.X + width * (.13f + index * .103f + .024f * (float)Math.Sin(seconds * 1.3 + index));
                float y = chamber.Y + height * (.86f - .62f * progress);
                float diameter = Math.Max(1.7f, width * (.009f + (index % 3) * .004f));
                _light.Width = Math.Max(.7f, diameter * .15f);
                _light.Color = Color.FromArgb(alpha, accent);
                graphics.DrawEllipse(_light, x, y, diameter, diameter);
                _accent.Color = Color.FromArgb(alpha, 239, 251, 242);
                graphics.FillEllipse(_accent, x + diameter * .18f, y + diameter * .12f, diameter * .25f, diameter * .25f);
            }
        }
        finally
        {
            graphics.Restore(state);
        }
    }

    private void DrawReadings(Graphics graphics, Color accent)
    {
        float labelSize = _layout.LabelSize;
        PointF temperature = _layout.Temperature;
        PointF load = _layout.Load;
        PointF temperatureValue = new(temperature.X, temperature.Y + labelSize * 1.4f);
        PointF loadValue = new(load.X, load.Y + labelSize * 1.4f);
        graphics.DrawString("Температура CPU", _labelFont!, _label, temperature, _type);
        graphics.DrawString(_temperatureText, _temperatureFont!, _ink, temperatureValue, _type);
        graphics.DrawString("Нагрузка", _labelFont!, _label, load, _type);
        graphics.DrawString(_loadText, _loadFont!, _ink, loadValue, _type);

        if (_load is not int value)
            return;

        float y = loadValue.Y + _layout.LoadSize * 1.28f;
        float width = _layout.TrackWidth;
        float height = Math.Max(1, labelSize * .11f);
        graphics.FillRectangle(_track, load.X, y, width, height);
        _accent.Color = accent;
        graphics.FillRectangle(_accent, load.X, y, width * value / 100, height);
    }

    private void ReleaseSizeResources()
    {
        _background?.Dispose();
        _waterClip?.Dispose();
        _labelFont?.Dispose();
        _temperatureFont?.Dispose();
        _loadFont?.Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        ReleaseSizeResources();
        _ink.Dispose();
        _label.Dispose();
        _track.Dispose();
        _accent.Dispose();
        _light.Dispose();
        _reflection.Dispose();
        _meniscus.Dispose();
        _type.Dispose();
    }

    private static int? Bounded(double? value, int lower, int upper) => value is double number && double.IsFinite(number)
        ? (int)Math.Round(Math.Clamp(number, lower, upper))
        : null;

    private static string Format(int? value, string unit) => value is int number
        ? string.Concat(number.ToString(CultureInfo.InvariantCulture), " ", unit)
        : string.Concat("— ", unit);

    private static Color Mix(Color from, Color to, float blend) => Color.FromArgb(
        (int)(from.R + (to.R - from.R) * blend),
        (int)(from.G + (to.G - from.G) * blend),
        (int)(from.B + (to.B - from.B) * blend));

    private readonly record struct SceneLayout(RectangleF Block, RectangleF Chamber, PointF Temperature, PointF Load,
        float LabelSize, float TemperatureSize, float LoadSize, float TrackWidth)
    {
        public static SceneLayout Create(Size size, bool round)
        {
            float width = size.Width;
            float height = size.Height;
            float extent = Math.Min(width, height);
            if (round)
            {
                var block = Centered(width / 2, (height - extent) / 2 + extent * .352f, extent * .565f);
                float left = (width - extent) / 2;
                float y = (height - extent) / 2 + extent * .665f;
                return new SceneLayout(block, Inset(block, .082f), new(left + extent * .20f, y), new(left + extent * .56f, y),
                    extent * .038f, extent * .087f, extent * .082f, extent * .18f);
            }

            if (width >= height * 1.3f)
            {
                var block = Centered(width * .735f, height * .5f, Math.Min(height * .885f, width * .494f));
                return new SceneLayout(block, Inset(block, .082f), new(width * .075f, height * .284f),
                    new(width * .075f, height * .615f), height * .048f, height * .145f, height * .078f, Math.Min(width * .24f, height * .45f));
            }

            if (height >= width * 1.6f)
            {
                var block = Centered(width * .5f, height * .515f, width * .84f);
                return new SceneLayout(block, Inset(block, .082f), new(width * .095f, height * .131f),
                    new(width * .095f, height * .735f), width * .053f, width * .188f, width * .123f, width * .70f);
            }

            var stacked = Centered(width * .5f, height * .46f - extent * .07f, extent * .68f);
            float readoutY = Math.Min(height - extent * .235f, stacked.Bottom + extent * .055f);
            return new SceneLayout(stacked, Inset(stacked, .082f), new(width * .108f, readoutY), new(width * .601f, readoutY),
                extent * .045f, extent * .101f, extent * .087f, extent * .27f);
        }

        private static RectangleF Centered(float x, float y, float side) => new(x - side / 2, y - side / 2, side, side);
    }
}
