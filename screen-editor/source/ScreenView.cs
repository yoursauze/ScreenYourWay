using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Screen = System.Windows.Forms.Screen;

namespace JungleScreen;

internal sealed class ScreenView : Window
{
    private readonly Screen screen;
    private readonly DisplayMonitor? route;
    private readonly MonitorOutput? output;
    private readonly Image image;
    private EventWaitHandle? reservation;
    private bool finished, positioned;
    private volatile bool topologyChanged;
    internal bool LostDisplay { get; private set; }
    internal bool HasFrame => image.Visibility == Visibility.Visible;

    internal ScreenView(Screen target, ImageSource source, bool external)
        : this(target, source, null, null)
    {
        if (external) throw new InvalidOperationException("Нужен проверенный маршрут Windows.");
    }

    internal ScreenView(DisplayMonitor target, DisplayChoice choice, JungleController controller)
        : this(target.Screen, null, target, new MonitorOutput(MonitorCatalog.Desktop.From(target.Screen),
            target.Key, choice, controller.OutputFrame, controller.TakeMonitorFrame, controller.ForgetMonitorFrame)) { }

    private ScreenView(Screen screen, ImageSource? source, DisplayMonitor? target, MonitorOutput? output)
    {
        this.screen = screen;
        route = target;
        this.output = output;
        Title = route != null ? "Редактор экрана · Вывод" : "Редактор экрана · Просмотр";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Black;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowActivated = route == null;
        image = new Image
        {
            Source = output?.Buffer ?? source,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Stretch = output?.Scaling ?? Stretch.Uniform,
            Visibility = route == null ? Visibility.Visible : Visibility.Hidden
        };
        if (output is { ViewRotation: not 0 }) image.LayoutTransform = new RotateTransform(output.ViewRotation);
        Content = new Grid { ClipToBounds = true, Children = { image } };
        KeyDown += (_, e) => { if (e.Key is Key.Escape or Key.F11) Close(); };
        MouseDoubleClick += (_, _) => Close();
        LocationChanged += (_, _) =>
        {
            if (positioned && route != null && !finished && WindowState == WindowState.Normal && !OnScreen())
                LoseDisplay();
        };
        Closed += (_, _) =>
        {
            finished = true;
            if (topologyChanged && route != null) LostDisplay = true;
            SystemEvents.DisplaySettingsChanged -= TopologyChanged;
            output?.Dispose();
            reservation?.Dispose();
        };
    }

    internal void Tick()
    {
        if (finished || !positioned || topologyChanged) return;
        if (output?.Tick() == true && !finished && !topologyChanged)
            image.Visibility = Visibility.Visible;
    }

    internal void Open()
    {
        try
        {
            if (route != null)
            {
                reservation = new EventWaitHandle(false, EventResetMode.ManualReset,
                    @"Local\JungleScreen.Monitor." + route.Key, out bool created);
                if (!created) throw new InvalidOperationException("Экран уже используется.");
            }
            if (!IsPresent()) throw new InvalidOperationException("Монитор отключён.");
            SystemEvents.DisplaySettingsChanged += TopologyChanged;
            var handle = new WindowInteropHelper(this).EnsureHandle();
            var bounds = screen.Bounds;
            bool Position() => SetWindowPos(handle, 0, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x14);

            if (!Position() || !IsPresent() || topologyChanged || finished)
                throw new InvalidOperationException("Проверьте выбранный монитор.");
            Show();
            // The first cross-monitor placement can trigger a DPI change.
            if (finished || !Position() || !IsPresent() || !OnScreen() || topologyChanged)
                throw new InvalidOperationException("Проверьте выбранный монитор.");
            positioned = true;
        }
        catch (Exception error)
        {
            if (!finished) Close();
            throw new InvalidOperationException("Монитор недоступен.", error);
        }
    }

    private bool OnScreen()
    {
        if (!GetWindowRect(new WindowInteropHelper(this).Handle, out var rect)) return false;
        var b = screen.Bounds;
        return rect.Left == b.Left && rect.Top == b.Top && rect.Right == b.Right && rect.Bottom == b.Bottom;
    }

    private bool IsPresent() => route != null
        ? MonitorCatalog.Discover().Any(route.SameRoute)
        : Screen.AllScreens.Any(s => s.DeviceName == screen.DeviceName && s.Bounds == screen.Bounds);

    private void TopologyChanged(object? sender, EventArgs e)
    {
        // The system notification may precede the dispatcher callback by a frame.
        topologyChanged = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send, new Action(LoseDisplay));
    }

    private void LoseDisplay()
    {
        if (finished) return;
        image.Visibility = Visibility.Hidden;
        LostDisplay = route != null;
        Close();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect { internal int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out WindowRect rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
}
