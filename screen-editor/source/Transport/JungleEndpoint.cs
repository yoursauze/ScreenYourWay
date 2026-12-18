using System.Diagnostics;
using System.Drawing;

namespace JungleScreen;

internal enum PanelKind { Flow, V4, Pm128, Cougar, Numeric }

internal sealed class DisplayInUseException : IOException
{
    internal DisplayInUseException(Exception? inner = null)
        : base("USB занят другой программой или доступ запрещён.", inner) { }
}

internal static class PanelAccess
{
    // Do not race a running host for a free port, even between its reconnect attempts.
    // Unknown clients are protected by exclusive opens, with no shared or reset fallback.
    internal static bool HostActive()
    {
        try
        {
            foreach (string name in new[] { "ThermalrightScreen", "CpuScreen", "TRCC" })
            {
                Process[] processes = Process.GetProcessesByName(name);
                foreach (Process process in processes) process.Dispose();
                if (processes.Length != 0) return true;
            }
            return false;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException
            or UnauthorizedAccessException or NotSupportedException)
        {
            return true;
        }
    }

    internal static void RequireAvailable(bool hostActive)
    {
        if (hostActive) throw new DisplayInUseException();
    }

    internal static PanelKind? Classify(Guid bus, string path)
    {
        if (bus == WindowsDeviceInterfaces.ComPort)
        {
            if (path.StartsWith(@"\\?\usb#vid_33c3&pid_7788#", StringComparison.OrdinalIgnoreCase)) return PanelKind.Flow;
            if (path.StartsWith(@"\\?\usb#vid_33c3&pid_7792#", StringComparison.OrdinalIgnoreCase)) return PanelKind.V4;
        }
        if (bus == WindowsDeviceInterfaces.Hid)
        {
            if (path.StartsWith(@"\\?\hid#vid_0416&pid_5302&mi_00#", StringComparison.OrdinalIgnoreCase)) return PanelKind.Pm128;
            if (WindowsDeviceInterfaces.PathMatches(path, @"\\?\hid#vid_1d6b&pid_0126")) return PanelKind.Cougar;
            if (WindowsDeviceInterfaces.PathMatches(path, @"\\?\hid#vid_0416&pid_8001")) return PanelKind.Numeric;
        }
        return null;
    }

    internal static IEnumerable<(PanelKind Kind, string Path)> Present(Guid bus)
    {
        string prefix = bus == WindowsDeviceInterfaces.ComPort ? @"\\?\usb" : @"\\?\hid";
        foreach (var path in WindowsDeviceInterfaces.GetPaths(bus, prefix))
            if (Classify(bus, path) is { } kind) yield return (kind, path);
    }
}

internal sealed class JungleEndpoint : IUsbSource
{
    private readonly string path;
    internal PanelKind Kind { get; }
    public string Key { get; }
    internal DisplayChoice Choice { get; }
    internal string Name => Kind switch
    {
        PanelKind.Flow => "Jungle Pro Flow 360",
        PanelKind.V4 => "Interstellar V4 LCD",
        PanelKind.Pm128 => "Thermalright PM128",
        _ => throw new NotSupportedException()
    };
    internal string Details => Kind switch
    {
        PanelKind.Flow => "USB · 960 × 480 · до 30 кадр/с",
        PanelKind.V4 => "USB · круг 360 × 360 · до 4 кадр/с",
        PanelKind.Pm128 => "USB HID · 480 × 1280 · до 22 кадр/с",
        _ => throw new NotSupportedException()
    };

    internal JungleEndpoint(PanelKind kind, string path, DisplayChoice? choice = null)
    {
        if (kind is not (PanelKind.Flow or PanelKind.V4 or PanelKind.Pm128)
            || PanelAccess.Classify(BusFor(kind), path) != kind)
            throw new NotSupportedException("Неизвестный интерфейс дисплея.");
        Kind = kind;
        this.path = path;
        Key = DisplayChoice.KeyFor(kind.ToString(), path);
        Choice = choice is { Valid: true } && choice.Key == Key ? choice : new(Key);
    }

    private static Guid BusFor(PanelKind kind) =>
        kind == PanelKind.Pm128 ? WindowsDeviceInterfaces.Hid : WindowsDeviceInterfaces.ComPort;

    internal JungleEndpoint WithChoice(DisplayChoice choice) => new(Kind, path, choice);

    internal static IReadOnlyList<JungleEndpoint> Discover() =>
        new[] { WindowsDeviceInterfaces.ComPort, WindowsDeviceInterfaces.Hid }
            .SelectMany(PanelAccess.Present)
            .Where(item => item.Kind is PanelKind.Flow or PanelKind.V4 or PanelKind.Pm128)
            .Select(item => new JungleEndpoint(item.Kind, item.Path)).ToArray();

    public async Task<IDisplayDevice> ConnectAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        PanelAccess.RequireAvailable(PanelAccess.HostActive());
        if (PanelAccess.Present(BusFor(Kind)).Count(p => p.Kind == Kind &&
            string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase)) != 1)
            throw new IOException("Выбранный интерфейс исчез.");
        token.ThrowIfCancellationRequested();
        IDisplayDevice device = Kind switch
        {
            PanelKind.Flow => await JungleLeopardDevice.ConnectAsync(path, token).ConfigureAwait(false),
            PanelKind.V4 => await InterstellarV4Device.ConnectAsync(path, token).ConfigureAwait(false),
            PanelKind.Pm128 => await ThermalrightPm128Device.ConnectAsync(path, token).ConfigureAwait(false),
            _ => throw new NotSupportedException()
        };
        try
        {
            token.ThrowIfCancellationRequested();
            PanelAccess.RequireAvailable(PanelAccess.HostActive());
            return new ActivePanel(device, Choice);
        }
        catch { device.Dispose(); throw; }
    }

    public override string ToString() => Name;

    private sealed class ActivePanel(IDisplayDevice device, DisplayChoice choice) : IDisplayDevice
    {
        private long nextCheck = Environment.TickCount64 + 1000;
        public DisplayProfile Profile { get; } = device.Profile with { Choice = choice };
        public bool RepeatsLastFrame => device.RepeatsLastFrame;
        public bool NeedsKeepAlive
        {
            get
            {
                // Also surrender the exclusive handle when a higher-priority host starts mid-stream.
                if (Environment.TickCount64 >= nextCheck)
                {
                    PanelAccess.RequireAvailable(PanelAccess.HostActive());
                    nextCheck = Environment.TickCount64 + 1000;
                }
                return device.NeedsKeepAlive;
            }
        }
        public Task KeepAliveAsync(CancellationToken token) => device.KeepAliveAsync(token);
        public Task SendAsync(byte[] jpeg, CancellationToken token) => device.SendAsync(jpeg, token);
        public Task SendPreparedAsync(byte[] jpeg, CancellationToken token) => device.SendPreparedAsync(jpeg, token);
        public void Dispose() => device.Dispose();
    }
}

internal sealed record DisplayProfile(string Name, string? Firmware, Size NativeSize,
    RotateFlipType Rotation, int RecommendedFps, int MaxJpegBytes, int JpegQuality, bool IsRound = false)
{
    internal DisplayChoice? Choice { get; init; }
    internal Size WireSize => Rotation is RotateFlipType.Rotate90FlipNone or RotateFlipType.Rotate270FlipNone
        ? new(NativeSize.Height, NativeSize.Width) : NativeSize;
}

internal interface IUsbSource
{
    string? Key => null;
    Task<IDisplayDevice> ConnectAsync(CancellationToken token);
}

internal interface IDisplayDevice : IDisposable
{
    DisplayProfile Profile { get; }
    bool RepeatsLastFrame => false;
    bool NeedsKeepAlive => false;
    Task KeepAliveAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    Task SendAsync(byte[] jpeg, CancellationToken cancellationToken);
    Task SendPreparedAsync(byte[] jpeg, CancellationToken token) => SendAsync(jpeg, token);
}
