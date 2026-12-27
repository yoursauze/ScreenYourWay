using System.Diagnostics;
using System.Drawing;

namespace JungleScreen;

internal enum PanelKind { Flow, V4, Pm128, Cougar, Numeric, Corsair }

internal sealed class DisplayInUseException : IOException
{
    internal DisplayInUseException(Exception? inner = null)
        : base("USB занят другой программой или доступ запрещён.", inner) { }
}

internal static class PanelAccess
{
    // Do not race a running host for a free port, even between its reconnect attempts.
    // Unknown clients are protected by exclusive opens, with no shared or reset fallback.
    internal static bool HostActive() => AnyRunning("ThermalrightScreen", "CpuScreen", "TRCC");
    internal static bool CougarHostActive() => AnyRunning("COUGAR LCD Editor", "StartCLE");
    internal static bool CorsairHostActive() => AnyRunning("iCUE", "Corsair.Service");

    private static bool AnyRunning(params string[] names)
    {
        try
        {
            foreach (string name in names)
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
            if (CougarDevice.MatchesPath(path)) return PanelKind.Cougar;
            if (CorsairDevice.MatchesPath(path)) return PanelKind.Corsair;
            if (WindowsDeviceInterfaces.PathMatches(path, @"\\?\hid#vid_0416&pid_8001")) return PanelKind.Numeric;
        }
        return null;
    }

    internal static IEnumerable<(PanelKind Kind, string Path)> Present(Guid bus, List<string>? notes = null)
    {
        string prefix = bus == WindowsDeviceInterfaces.ComPort ? @"\\?\usb" : @"\\?\hid";
        return Candidates(bus, WindowsDeviceInterfaces.GetPaths(bus, prefix), notes);
    }

    // Count the entire VID/PID family before discarding unknown interfaces. A second
    // collection or a duplicate must not make the remaining path look unambiguous.
    internal static IEnumerable<(PanelKind Kind, string Path)> Candidates(Guid bus,
        IEnumerable<string> paths, List<string>? notes = null)
    {
        var all = paths.ToArray();
        int cougarCount = bus == WindowsDeviceInterfaces.Hid ? all.Count(CougarDevice.SameFamily) : 0;
        int corsairCount = bus == WindowsDeviceInterfaces.Hid ? all.Count(CorsairDevice.SameFamily) : 0;
        if (cougarCount > 1) notes?.Add("Несколько интерфейсов COUGAR. Подключение исключено.");
        if (corsairCount > 1) notes?.Add("Несколько интерфейсов Corsair ELITE LCD. Подключение исключено.");
        foreach (var group in all.GroupBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (Classify(bus, group.Key) is not { } kind) continue;
            if (kind != PanelKind.Numeric && group.Count() != 1)
            {
                notes?.Add("Неоднозначные интерфейсы USB исключены.");
                continue;
            }
            if (kind == PanelKind.Cougar && cougarCount != 1 || kind == PanelKind.Corsair && corsairCount != 1)
                continue;
            yield return (kind, group.Key);
        }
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
        PanelKind.Pm128 => "Thermalright LCD",
        PanelKind.Cougar => CougarDevice.Name,
        PanelKind.Corsair => CorsairDevice.Name,
        _ => throw new NotSupportedException()
    };
    internal string Details => Kind switch
    {
        PanelKind.Flow => "USB · 960 × 480 · до 30 кадр/с",
        PanelKind.V4 => "USB · круг 360 × 360 · до 4 кадр/с",
        PanelKind.Pm128 => "USB HID · модель и размер определятся при подключении",
        PanelKind.Cougar => "USB HID · 1920 × 462 · JPEG · до 1 кадра/с",
        PanelKind.Corsair => "USB HID · круг 480 × 480 · JPEG · экспериментально",
        _ => throw new NotSupportedException()
    };

    internal JungleEndpoint(PanelKind kind, string path, DisplayChoice? choice = null)
    {
        if (kind is not (PanelKind.Flow or PanelKind.V4 or PanelKind.Pm128 or PanelKind.Cougar or PanelKind.Corsair)
            || PanelAccess.Classify(BusFor(kind), path) != kind)
            throw new NotSupportedException("Неизвестный интерфейс дисплея.");
        Kind = kind;
        this.path = path;
        Key = DisplayChoice.KeyFor(kind.ToString(), path);
        Choice = choice is { Valid: true } && choice.Key == Key ? choice : new(Key);
    }

    private static Guid BusFor(PanelKind kind) =>
        kind is PanelKind.Pm128 or PanelKind.Cougar or PanelKind.Corsair
            ? WindowsDeviceInterfaces.Hid : WindowsDeviceInterfaces.ComPort;

    internal JungleEndpoint WithChoice(DisplayChoice choice) => new(Kind, path, choice);

    internal static IReadOnlyList<JungleEndpoint> Discover() =>
        new[] { WindowsDeviceInterfaces.ComPort, WindowsDeviceInterfaces.Hid }
            .SelectMany(bus => PanelAccess.Present(bus))
            .Where(item => item.Kind != PanelKind.Numeric)
            .Where(item => item.Kind != PanelKind.Cougar || !PanelAccess.CougarHostActive())
            .Where(item => item.Kind != PanelKind.Corsair || !PanelAccess.CorsairHostActive())
            .Select(item => new JungleEndpoint(item.Kind, item.Path)).ToArray();

    private void RequireSelected()
    {
        PanelAccess.RequireAvailable(PanelAccess.HostActive() ||
            Kind == PanelKind.Cougar && PanelAccess.CougarHostActive() ||
            Kind == PanelKind.Corsair && PanelAccess.CorsairHostActive());
        RequirePresent(PanelAccess.Present(BusFor(Kind)));
    }

    internal void RequirePresent(IEnumerable<(PanelKind Kind, string Path)> candidates)
    {
        if (candidates.Count(p => p.Kind == Kind &&
            string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase)) != 1)
            throw new IOException("Выбранный интерфейс исчез или неоднозначен.");
    }

    public async Task<IDisplayDevice> ConnectAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequireSelected();
        token.ThrowIfCancellationRequested();
        IDisplayDevice device = Kind switch
        {
            PanelKind.Flow => await JungleLeopardDevice.ConnectAsync(path, token).ConfigureAwait(false),
            PanelKind.V4 => await InterstellarV4Device.ConnectAsync(path, token).ConfigureAwait(false),
            PanelKind.Pm128 => await ThermalrightPm128Device.ConnectAsync(path, token).ConfigureAwait(false),
            PanelKind.Cougar => await CougarDevice.ConnectAsync(path, RequireSelected, token).ConfigureAwait(false),
            PanelKind.Corsair => CorsairDevice.Connect(path, RequireSelected, token),
            _ => throw new NotSupportedException()
        };
        try
        {
            token.ThrowIfCancellationRequested();
            if (Kind is PanelKind.Cougar or PanelKind.Corsair) RequireSelected();
            else PanelAccess.RequireAvailable(PanelAccess.HostActive());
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
                // COUGAR and Corsair also check the path and their own hosts during long uploads.
                if (device is not (CougarDevice or CorsairDevice) && Environment.TickCount64 >= nextCheck)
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
    internal bool SendOnChange { get; init; }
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
