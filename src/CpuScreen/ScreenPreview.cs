using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using CpuScreen.Telemetry;
using CpuScreen.Visual;

namespace CpuScreen;

internal sealed class ScreenPreview : Control
{
    private readonly CpuScene scene = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 30 };
    private Bitmap? frame;
    private ScreenCanvas canvas = ScreenCanvas.Wide;

    public ScreenPreview()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = Color.FromArgb(8, 12, 12);
        timer.Tick += (_, _) => Invalidate();
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public CpuReading Reading { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ScreenCanvas Canvas
    {
        get => canvas;
        set
        {
            if (canvas == value)
                return;
            canvas = value;
            frame?.Dispose();
            frame = null;
            Invalidate();
        }
    }

    public void SetAnimating(bool active)
    {
        timer.Enabled = active;
        if (active)
            Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var destination = ScreenCanvas.Fit(canvas.Size, ClientRectangle);
        if (destination.IsEmpty)
            return;

        frame ??= new Bitmap(canvas.Size.Width, canvas.Size.Height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(frame))
            scene.Render(graphics, canvas.Size, Reading, clock.Elapsed.TotalSeconds, canvas.Round);
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
        e.Graphics.DrawImage(frame, destination, 0, 0, frame.Width, frame.Height, GraphicsUnit.Pixel);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            frame?.Dispose();
            scene.Dispose();
        }
        base.Dispose(disposing);
    }
}
