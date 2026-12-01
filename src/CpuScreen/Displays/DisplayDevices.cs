namespace CpuScreen.Displays;

internal enum DisplayKind
{
    JungleLeopard,
    InterstellarV4,
    ThermalrightPm128
}

internal sealed record DisplayProfile(string Name, string? Firmware, Size NativeSize,
    RotateFlipType Rotation, int RecommendedFps, int MaxJpegBytes, int JpegQuality, bool IsRound = false)
{
    internal Size WireSize => Rotation == RotateFlipType.Rotate270FlipNone
        ? new Size(NativeSize.Height, NativeSize.Width) : NativeSize;
}

internal interface IDisplayDevice : IDisposable
{
    DisplayProfile Profile { get; }
    Task SendAsync(byte[] jpeg, CancellationToken cancellationToken);
}

internal sealed class DisplayEndpoint(DisplayKind kind, string path)
{
    internal DisplayKind Kind => kind;
    internal string Name => kind switch
    {
        DisplayKind.JungleLeopard => "Jungle Leopard · USB 33C3:7788",
        DisplayKind.InterstellarV4 => "Interstellar V4 · USB 33C3:7792",
        DisplayKind.ThermalrightPm128 => "Thermalright · USB 0416:5302",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal async Task<IDisplayDevice> ConnectAsync(CancellationToken cancellationToken)
    {
        return kind switch
        {
            DisplayKind.JungleLeopard => await JungleLeopardDevice.ConnectAsync(path, cancellationToken)
                .ConfigureAwait(false),
            DisplayKind.InterstellarV4 => await InterstellarV4Device.ConnectAsync(path, cancellationToken)
                .ConfigureAwait(false),
            DisplayKind.ThermalrightPm128 => await ThermalrightPm128Device.ConnectAsync(path, cancellationToken)
                .ConfigureAwait(false),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }

    public override string ToString() => Name;
}

internal static class DisplayDevices
{
    internal static IReadOnlyList<DisplayEndpoint> Discover()
    {
        const string jungleUsb = @"\\?\usb#vid_33c3&pid_7788";
        const string interstellarUsb = @"\\?\usb#vid_33c3&pid_7792";
        const string thermalrightHid = @"\\?\hid#vid_0416&pid_5302&mi_00";
        var endpoints = new List<DisplayEndpoint>();
        foreach (string path in WindowsDeviceInterfaces.GetPaths(WindowsDeviceInterfaces.ComPort, jungleUsb))
            endpoints.Add(new(DisplayKind.JungleLeopard, path));
        foreach (string path in WindowsDeviceInterfaces.GetPaths(WindowsDeviceInterfaces.ComPort, interstellarUsb))
        {
            if (path[interstellarUsb.Length] == '#')
                endpoints.Add(new(DisplayKind.InterstellarV4, path));
        }
        foreach (string path in WindowsDeviceInterfaces.GetPaths(WindowsDeviceInterfaces.Hid, thermalrightHid))
            endpoints.Add(new(DisplayKind.ThermalrightPm128, path));
        return endpoints;
    }
}
