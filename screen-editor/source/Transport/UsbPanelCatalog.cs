using System.Drawing;

namespace JungleScreen;

// Only compiled, reviewed drivers can open an interface. No wildcard VID/PID or user commands.
internal sealed record UsbDriver(PanelKind Kind, Guid Bus, string Name, string Details,
    Func<string, bool> Matches, Func<string, Action, CancellationToken, Task<IDisplayDevice>> Open,
    Func<string, bool>? Family = null, Func<bool>? Busy = null);

internal static class UsbPanelCatalog
{
    // Cooling controllers can share VID/PID across revisions. Inventory only,
    // independent of the list of writable drivers and of any live connection.
    private static readonly (string Vid, string Pid, string Model)[] Candidates = [
        ("2000", "3000", "ID-COOLING FX240 LCD"),
        ("1E71", "3008", "NZXT Kraken Z53/Z63/Z73"),
        ("1E71", "300C", "NZXT Kraken Elite 2023"),
        ("1E71", "300E", "NZXT Kraken 2023"),
        ("1E71", "3012", "NZXT Kraken Elite RGB 2024"),
        ("1E71", "3014", "NZXT Kraken Plus 2024"),
        ("0B05", "1988", "ASUS Ryujin II 360"),
        ("0B05", "1BCB", "ASUS Ryujin III Extreme"),
        ("0B05", "1AA2", "ASUS Ryujin III 360"),
        ("0B05", "1ADE", "ASUS Ryujin III EVA"),
        ("0B05", "1ADA", "ASUS Ryujin III White")
    ];

    internal static void DescribeCandidates(string[] hidPaths, List<string> notes)
    {
        foreach (var (vid, pid, model) in Candidates)
        {
            string prefix = $@"\\?\hid#vid_{vid}&pid_{pid}";
            if (hidPaths.Any(p => WindowsDeviceInterfaces.PathMatches(p, prefix)))
                notes.Add($"{vid}:{pid} · возможно, {model}. Только обнаружение, вывод недоступен.");
        }
    }

    internal static readonly JpegHidModel Corsair = new(0x1b1c, 0x0c39,
        new("Corsair ELITE LCD", null, new(480, 480), RotateFlipType.RotateNoneFlipNone,
            30, 512 * 1024, 85, IsRound: true) { SendOnChange = true },
        CorsairProtocol.PayloadSize, CorsairProtocol.WriteReport);

    internal static readonly JpegHidModel DeckPlus = Strip(0x0084, "Elgato Stream Deck +", 800, RotateFlipType.RotateNoneFlipNone);
    internal static readonly JpegHidModel DeckPlusXL = Strip(0x00c6, "Elgato Stream Deck + XL", 1200, RotateFlipType.Rotate270FlipNone);

    private static JpegHidModel Strip(int product, string name, int width, RotateFlipType rotation)
    {
        var panel = new DisplayProfile(name, null, new(width, 100), rotation, 30, 256 * 1024, 85)
            { SendOnChange = true };
        return new(0x0fd9, product, panel, DeckStripProtocol.PayloadSize,
            (report, jpeg, sequence) => DeckStripProtocol.WriteReport(report, jpeg, sequence, panel.WireSize));
    }

    private static UsbDriver Hid(PanelKind kind, JpegHidModel model, Func<bool> busy)
    {
        var panel = model.Panel;
        var shape = panel.IsRound ? "круг" : "полоса";
        return new(kind, WindowsDeviceInterfaces.Hid, panel.Name,
            $"USB HID · {shape} {panel.NativeSize.Width} × {panel.NativeSize.Height} · JPEG · экспериментально",
            model.MatchesPath, (path, guard, token) => Task.FromResult<IDisplayDevice>(
                JpegHidDevice.Connect(model, path, guard, token)), model.SameFamily, busy);
    }

    internal static readonly IReadOnlyList<UsbDriver> Drivers = [
        new(PanelKind.Flow, WindowsDeviceInterfaces.ComPort, "Jungle Pro Flow 360", "USB · 960 × 480 · цель 30 кадр/с",
            path => path.StartsWith(@"\\?\usb#vid_33c3&pid_7788#", StringComparison.OrdinalIgnoreCase),
            async (path, _, token) => await JungleLeopardDevice.ConnectAsync(path, token).ConfigureAwait(false)),
        new(PanelKind.V4, WindowsDeviceInterfaces.ComPort, "Interstellar V4 LCD", "USB · круг 360 × 360 · цель 30 кадр/с",
            path => path.StartsWith(@"\\?\usb#vid_33c3&pid_7792#", StringComparison.OrdinalIgnoreCase),
            async (path, _, token) => await InterstellarV4Device.ConnectAsync(path, token).ConfigureAwait(false)),
        new(PanelKind.Pm128, WindowsDeviceInterfaces.Hid, "Thermalright LCD", "USB HID · модель и размер определятся при подключении",
            path => path.StartsWith(@"\\?\hid#vid_0416&pid_5302&mi_00#", StringComparison.OrdinalIgnoreCase),
            async (path, _, token) => await ThermalrightPm128Device.ConnectAsync(path, token).ConfigureAwait(false)),
        new(PanelKind.Cougar, WindowsDeviceInterfaces.Hid, CougarDevice.Name, "USB HID · 1920 × 462 · JPEG с подтверждением",
            CougarDevice.MatchesPath, async (path, guard, token) =>
                await CougarDevice.ConnectAsync(path, guard, token).ConfigureAwait(false),
            CougarDevice.SameFamily, PanelAccess.CougarHostActive),
        Hid(PanelKind.Corsair, Corsair, PanelAccess.CorsairHostActive),
        Hid(PanelKind.DeckPlus, DeckPlus, PanelAccess.DeckHostActive),
        Hid(PanelKind.DeckPlusXL, DeckPlusXL, PanelAccess.DeckHostActive)
    ];

    internal static UsbDriver Driver(PanelKind kind) =>
        Drivers.SingleOrDefault(d => d.Kind == kind) ?? throw new NotSupportedException("Нет драйвера дисплея.");
}
