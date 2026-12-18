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
    private readonly Image image;
    private EventWaitHandle? reservation;
    private bool finished, positioned;
    internal bool LostDisplay { get; private set; }

    internal ScreenView(Screen target, ImageSource source, bool external)
        : this(target, source, null, null)
    {
        if (external) throw new InvalidOperationException("Нужен проверенный маршрут Windows.");
    }

    internal ScreenView(DisplayMonitor target, ImageSource source, DisplayChoice choice)
        : this(target.Screen, source, target, choice)
    {
        if (!choice.Valid || choice.Key != target.Key) throw new InvalidOperationException("Проверьте выбранный экран.");
    }

    private ScreenView(Screen screen, ImageSource source, DisplayMonitor? target, DisplayChoice? choice)
    {
        this.screen = screen;
        route = target;
        Title = route != null ? "Редактор экрана · Вывод" : "Редактор экрана · Просмотр";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Black;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowActivated = route == null;
        image = new Image
        {
            Source = source,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Stretch = choice?.Fill == true ? Stretch.UniformToFill : Stretch.Uniform,
            Visibility = route == null ? Visibility.Visible : Visibility.Hidden
        };
        if (choice is { Rotation: not 0 }) image.LayoutTransform = new RotateTransform(choice.Rotation);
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
            SystemEvents.DisplaySettingsChanged -= TopologyChanged;
            reservation?.Dispose();
        };
    }

    internal void ShowFrame()
    {
        if (!finished) image.Visibility = Visibility.Visible;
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

            if (!Position() || !IsPresent()) throw new InvalidOperationException("Проверьте выбранный монитор.");
            Show();
            // The first cross-monitor placement can trigger a DPI change.
            if (!Position() || !IsPresent() || !OnScreen())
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

    private void TopologyChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send, new Action(LoseDisplay));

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
