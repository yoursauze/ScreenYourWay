using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using CpuScreen.Displays;
using CpuScreen.Telemetry;
using CpuScreen.Visual;

namespace CpuScreen;

internal sealed class PanelOutput
{
    private PanelStatus status = new("Подключение", null, 0, 0, 0, 0, 0, false);

    public PanelStatus Status => Volatile.Read(ref status);

    public async Task RunAsync(DisplayEndpoint endpoint, CpuTelemetry telemetry, CancellationToken token)
    {
        using var session = new Mutex(false, @"Local\CpuScreen.UsbOutput", out var ownsSession);
        if (!ownsSession)
            throw new InvalidOperationException("Другой экземпляр «Экран CPU» уже выводит кадры на USB.");
        await RunAsync(endpoint.ConnectAsync, () => telemetry.Current, token).ConfigureAwait(false);
    }

    internal async Task RunAsync(Func<CancellationToken, Task<IDisplayDevice>> connect, Func<CpuReading> sample, CancellationToken token)
    {
        try
        {
            using var device = await connect(token).ConfigureAwait(false);
            var profile = device.Profile;
            using var scene = new CpuScene();
            using var frame = new Bitmap(profile.WireSize.Width, profile.WireSize.Height, PixelFormat.Format24bppRgb);
            using var orientation = CreateOrientation(profile);
            using var jpeg = new PanelJpeg();
            using var pacer = new FramePacer();
            var period = TimeSpan.FromSeconds(1d / profile.RecommendedFps);
            var clock = Stopwatch.StartNew();
            long sent = 0, tooLarge = 0;
            var previousWrite = TimeSpan.Zero;
            var nextFrame = TimeSpan.Zero;
            while (!token.IsCancellationRequested)
            {
                var now = clock.Elapsed;
                var started = Stopwatch.GetTimestamp();
                using (var graphics = Graphics.FromImage(frame))
                {
                    if (orientation is not null)
                        graphics.Transform = orientation;
                    scene.Render(graphics, profile.NativeSize, sample(), now.TotalSeconds, profile.IsRound);
                }

                var bytes = jpeg.Encode(frame, profile.JpegQuality, profile.MaxJpegBytes);
                var renderMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                var writeMs = 0d;
                var gapMs = 0d;
                if (bytes is null)
                {
                    tooLarge++;
                }
                else
                {
                    var writeStarted = Stopwatch.GetTimestamp();
                    await device.SendAsync(bytes, token).ConfigureAwait(false);
                    writeMs = Stopwatch.GetElapsedTime(writeStarted).TotalMilliseconds;
                    var completed = clock.Elapsed;
                    gapMs = sent == 0 ? 0 : (completed - previousWrite).TotalMilliseconds;
                    previousWrite = completed;
                    sent++;
                }

                Volatile.Write(ref status, new PanelStatus(profile.Name, profile.Firmware, sent, tooLarge, renderMs, writeMs, gapMs, pacer.IsHighResolution));
                nextFrame += period;
                var remaining = nextFrame - clock.Elapsed;
                if (remaining > TimeSpan.Zero)
                    await pacer.WaitAsync(remaining, token).ConfigureAwait(false);
                else
                    nextFrame = clock.Elapsed;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    internal static Matrix? CreateOrientation(DisplayProfile profile) => profile.Rotation switch
    {
        RotateFlipType.RotateNoneFlipNone => null,
        RotateFlipType.Rotate270FlipNone => new Matrix(0, -1, 1, 0, 0, profile.NativeSize.Width),
        _ => throw new NotSupportedException($"Поворот {profile.Rotation} пока не поддерживается.")
    };
}

internal sealed record PanelStatus(string Name, string? Firmware, long Sent, long TooLarge, double RenderMs, double WriteMs, double IntervalMs, bool HighResolution);

internal sealed class PanelJpeg : IDisposable
{
    private static readonly ImageCodecInfo Codec = ImageCodecInfo.GetImageEncoders().Single(item => item.FormatID == ImageFormat.Jpeg.Guid);
    private readonly MemoryStream buffer = new();
    private const int MinimumQuality = 24;

    public byte[]? Encode(Bitmap frame, int initialQuality, int maxBytes)
    {
        var quality = Math.Clamp(initialQuality, MinimumQuality, 100);
        using var parameters = new EncoderParameters(1);
        while (true)
        {
            buffer.SetLength(0);
            using var qualityParameter = new EncoderParameter(Encoder.Quality, (long)quality);
            parameters.Param[0] = qualityParameter;
            try { frame.Save(buffer, Codec, parameters); }
            finally { parameters.Param[0] = null!; }
            if (buffer.Length <= maxBytes)
                return buffer.ToArray();
            if (quality == MinimumQuality)
                return null;
            quality = Math.Max(MinimumQuality, quality - 12);
        }
    }

    public void Dispose() => buffer.Dispose();
}
