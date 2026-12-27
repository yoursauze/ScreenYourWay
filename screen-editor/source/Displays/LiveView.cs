using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Bitmap = System.Drawing.Bitmap;
using PixelSize = System.Drawing.Size;
using Rectangle = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;

namespace JungleScreen;

internal sealed class LiveView : Window
{
    internal const string CaptureTitle = "Редактор экрана · Захват";
    private readonly PixelSize pixels;
    private readonly Image image = new() { Visibility = Visibility.Hidden, Stretch = Stretch.Uniform };
    private bool finished;

    internal LiveView(DisplayProfile profile)
    {
        pixels = profile.NativeSize;
        Title = CaptureTitle;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brushes.Black;
        UseLayoutRounding = SnapsToDevicePixels = true;
        Width = pixels.Width;
        Height = pixels.Height;
        Content = image;

        SourceInitialized += (_, _) => Place(center: true);
        // WPF applies the suggested DPI rectangle during the notification.
        // Fit again after that move, including a change of monitor during a drag.
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(() => Place(), DispatcherPriority.Loaded);
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            e.Handled = true;
            DragMove();
            Place();
        };
        IsVisibleChanged += (_, _) => { if (!IsVisible) ClearFrame(); };
        Closed += (_, _) =>
        {
            finished = true;
            ClearFrame();
        };
    }

    // Both the work area (including negative origins) and the desired frame are
    // physical pixels. Round once on that grid, then convert to WPF units.
    internal static Rect Placement(PixelSize frame, Rectangle work, DpiScale dpi, Point? position)
    {
        double scale = Math.Min(1, Math.Min((double)work.Width / frame.Width, (double)work.Height / frame.Height));
        double w = Math.Max(1, Math.Round(frame.Width * scale));
        double h = Math.Max(1, Math.Round(frame.Height * scale));
        double x = position?.X ?? work.Left + (work.Width - w) / 2;
        double y = position?.Y ?? work.Top + (work.Height - h) / 2;
        return new Rect(Math.Clamp(Math.Round(x), work.Left, work.Right - w) / dpi.DpiScaleX,
            Math.Clamp(Math.Round(y), work.Top, work.Bottom - h) / dpi.DpiScaleY,
            w / dpi.DpiScaleX, h / dpi.DpiScaleY);
    }

    private void Place(bool center = false, int dx = 0, int dy = 0)
    {
        if (finished || WindowState != WindowState.Normal) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0) return;
        var work = Screen.FromHandle(handle).WorkingArea;
        if (work.Width <= 0 || work.Height <= 0) return;
        Point? position = center ? null : PointToScreen(new Point()) + new Vector(dx, dy);
        var bounds = Placement(pixels, work, VisualTreeHelper.GetDpi(this), position);
        Width = bounds.Width;
        Height = bounds.Height;
        Left = bounds.Left;
        Top = bounds.Top;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Left: Place(dx: -10); break;
            case Key.Right: Place(dx: 10); break;
            case Key.Up: Place(dy: -10); break;
            case Key.Down: Place(dy: 10); break;
            default: return;
        }
        e.Handled = true;
    }

    private void ClearFrame()
    {
        image.Visibility = Visibility.Hidden;
        image.Source = null;
    }

    internal void Present(Bitmap frame)
    {
        if (!CheckAccess())
        {
            Dispatcher.Invoke(() => Present(frame));
            return;
        }
        if (finished) return;
        // The caller can reuse or dispose the bitmap as soon as Present returns.
        // AdaptiveCanvas has already applied the angle to the native pixel grid.
        var buffer = image.Source as WriteableBitmap ?? MonitorOutput.NewBuffer(pixels);
        if (!MonitorOutput.WriteFrame(buffer, frame))
        {
            ClearFrame();
            return;
        }
        image.Source = buffer;
        image.Visibility = Visibility.Visible;
    }
}
