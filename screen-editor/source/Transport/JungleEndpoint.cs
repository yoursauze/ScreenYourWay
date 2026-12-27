using System.Diagnostics;
using System.Drawing;

namespace JungleScreen;

internal enum PanelKind { Flow, V4, Pm128, Cougar, Numeric, Corsair, DeckPlus, DeckPlusXL }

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

    internal static bool DeckHostActive() => AnyRunning("StreamDeck", "StreamDeckService");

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
        if (bus == WindowsDeviceInterfaces.Hid && WindowsDeviceInterfaces.PathMatches(path, @"\\?\hid#vid_0416&pid_8001"))
            return PanelKind.Numeric;
        PanelKind? match = null;
        foreach (var driver in UsbPanelCatalog.Drivers)
        {
            if (driver.Bus != bus || !driver.Matches(path)) continue;
            if (match != null) return null;
            match = driver.Kind;
        }
        return match;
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
        if (notes != null && bus == WindowsDeviceInterfaces.Hid)
            UsbPanelCatalog.DescribeCandidates(all, notes);
        HashSet<PanelKind> excluded = [];
        foreach (var driver in UsbPanelCatalog.Drivers)
        {
            if (driver.Bus != bus || driver.Family == null) continue;
            int count = all.Count(driver.Family);
            if (count != 1) excluded.Add(driver.Kind);
            if (count > 1) notes?.Add($"Несколько интерфейсов {driver.Name}. Подключение исключено.");
        }
        foreach (var group in all.GroupBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (Classify(bus, group.Key) is not { } kind) continue;
            if (kind != PanelKind.Numeric && group.Count() != 1)
            {
                notes?.Add("Неоднозначные интерфейсы USB исключены.");
                continue;
            }
            if (excluded.Contains(kind)) continue;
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
    private readonly UsbDriver driver;
    internal string Name => driver.Name;
    internal string Details => driver.Details;

    internal JungleEndpoint(PanelKind kind, string path, DisplayChoice? choice = null)
    {
        driver = UsbPanelCatalog.Driver(kind);
        if (PanelAccess.Classify(driver.Bus, path) != kind)
            throw new NotSupportedException("Неизвестный интерфейс дисплея.");
        Kind = kind;
        this.path = path;
        Key = DisplayChoice.KeyFor(kind.ToString(), path);
        Choice = choice is { Valid: true } && choice.Key == Key ? choice : new(Key);
    }

    internal JungleEndpoint WithChoice(DisplayChoice choice) => new(Kind, path, choice);

    internal static IReadOnlyList<JungleEndpoint> Discover() =>
        new[] { WindowsDeviceInterfaces.ComPort, WindowsDeviceInterfaces.Hid }
            .SelectMany(bus => PanelAccess.Present(bus))
            .Where(item => item.Kind != PanelKind.Numeric)
            .Where(item => UsbPanelCatalog.Driver(item.Kind).Busy?.Invoke() != true)
            .Select(item => new JungleEndpoint(item.Kind, item.Path)).ToArray();

    private void RequireSelected()
    {
        PanelAccess.RequireAvailable(PanelAccess.HostActive() || driver.Busy?.Invoke() == true);
        RequirePresent(PanelAccess.Present(driver.Bus));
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
        IDisplayDevice device = await driver.Open(path, RequireSelected, token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            if (driver.Family != null) RequireSelected();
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
                // COUGAR and JPEG HID devices also check the path and their own hosts during long uploads.
                if (device is not (CougarDevice or JpegHidDevice) && Environment.TickCount64 >= nextCheck)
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
    internal bool FixedPayload { get; init; }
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
