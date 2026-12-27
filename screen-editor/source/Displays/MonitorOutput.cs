using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace JungleScreen;

// One dispatcher-owned session per external window. The renderer owns the pending
// request until TakeMonitorFrame transfers the bitmap or ForgetMonitorFrame cancels it.
internal sealed class MonitorOutput : IDisposable
{
    internal delegate Bitmap? ReadCommitted(long known, out long number);
    private readonly ReadCommitted committed;
    private readonly Func<DisplayProfile, Bitmap?> take;
    private readonly Action forget;
    private long last;
    private bool stopped, reading;

    internal DisplayProfile? Profile { get; }
    internal WriteableBitmap Buffer { get; }
    internal Stretch Scaling { get; }
    internal int ViewRotation { get; }

    internal MonitorOutput(MonitorCatalog.Desktop desktop, string key, DisplayChoice choice,
        ReadCommitted committed, Func<DisplayProfile, Bitmap?> take, Action forget)
    {
        var bounds = desktop.Bounds;
        if (!choice.Valid || choice.Key != key || desktop.Primary || bounds.Contains(0, 0) ||
            bounds.Width <= 0 || bounds.Height <= 0)
            throw new InvalidOperationException("Проверьте выбранный экран.");

        this.committed = committed;
        this.take = take;
        this.forget = forget;
        if (choice.Adaptive && !choice.Fill && AdaptiveSize(bounds.Size) is { } size)
        {
            // Bounds already reflect Windows orientation and physical pixels. The
            // renderer applies the mounting angle and returns this same native size.
            Profile = new("Windows", null, size, RotateFlipType.RotateNoneFlipNone,
                RecommendedFps: 30, MaxJpegBytes: 0, JpegQuality: 0) { Choice = choice };
            Scaling = Stretch.Fill;
        }
        else
        {
            ViewRotation = choice.Rotation;
            Scaling = choice.Fill ? Stretch.UniformToFill : Stretch.Uniform;
        }
        Buffer = NewBuffer(Profile?.NativeSize ?? JungleSceneService.NativeSize);
    }

    // Test the final pixel grid. A narrow 4K monitor can fall below the layout's
    // minimum only after scaling. Fit just this session and keep the saved choice.
    internal static Size? AdaptiveSize(Size size)
    {
        const int limit = 1920;
        int longest = Math.Max(size.Width, size.Height);
        int Scale(int side) => (int)(((long)side * limit + longest / 2) / longest);
        if (longest > limit) size = new(Scale(size.Width), Scale(size.Height));
        return size is { Width: >= 160, Height: >= 160 } ? size : null;
    }

    internal static WriteableBitmap NewBuffer(Size size) =>
        new(size.Width, size.Height, 96, 96, PixelFormats.Bgr32, null);

    internal static bool WriteFrame(WriteableBitmap buffer, Bitmap frame)
    {
        int width = buffer.PixelWidth, height = buffer.PixelHeight;
        if (frame.Width != width || frame.Height != height) return false;
        var data = frame.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly,
            PixelFormat.Format32bppRgb);
        try { buffer.WritePixels(new(0, 0, width, height), data.Scan0, checked(data.Stride * height), data.Stride); }
        finally { frame.UnlockBits(data); }
        return true;
    }

    internal bool Tick()
    {
        Buffer.VerifyAccess();
        if (stopped || reading) return false;
        reading = true;
        try
        {
            long number = last;
            using var frame = Profile is { } profile ? take(profile) : committed(last, out number);
            if (stopped || frame == null || !WriteFrame(Buffer, frame)) return false;
            last = number;
            return !stopped;
        }
        finally { reading = false; }
    }

    public void Dispose()
    {
        Buffer.VerifyAccess();
        if (stopped) return;
        stopped = true;
        if (Profile != null) forget();
    }
}
