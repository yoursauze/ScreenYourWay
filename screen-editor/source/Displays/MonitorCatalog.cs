using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using Screen = System.Windows.Forms.Screen;

namespace JungleScreen;

internal sealed record DisplayMonitor(string Key, string Name, string Details, Screen Screen, uint Rotation)
{
    internal bool SameRoute(DisplayMonitor other) => Key == other.Key && Rotation == other.Rotation
        && MonitorCatalog.Desktop.From(Screen).Matches(MonitorCatalog.Desktop.From(other.Screen));
}

internal static class MonitorCatalog
{
    private static readonly StringComparer GdiNames = StringComparer.OrdinalIgnoreCase;

    internal readonly record struct Desktop(string DeviceName, bool Primary, Rectangle Bounds)
    {
        internal static Desktop From(Screen screen) => new(screen.DeviceName, screen.Primary, screen.Bounds);
        internal bool Matches(Desktop other) => GdiNames.Equals(DeviceName, other.DeviceName)
            && Bounds == other.Bounds && Primary == other.Primary;
    }

    internal sealed record TargetName(string Friendly, string DevicePath);
    internal sealed record Match(int ScreenIndex, string Key, string Name, string Details, uint Rotation);

    // CCD structures for the x64 Windows SDK. No SetDisplayConfig, handles or device IO.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal readonly record struct Key(long Adapter, uint Id);

    [StructLayout(LayoutKind.Explicit, Size = 72)]
    internal struct PathInfo
    {
        [FieldOffset(0)] public Key Source;
        [FieldOffset(20)] public Key Target;
        [FieldOffset(36)] public int Technology;
        [FieldOffset(40)] public uint Rotation;
        [FieldOffset(48)] public uint Numerator;
        [FieldOffset(52)] public uint Denominator;
        [FieldOffset(60)] public int Available;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct Mode { [FieldOffset(0)] public uint Type; }

    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
    private struct SourceName
    {
        public uint Type, Size;
        public Key Source;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
    }

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint n, [Out] PathInfo[] paths,
        ref uint m, [Out] Mode[] modes, nint topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref SourceName source);

    private static PathInfo[] Paths()
    {
        const uint active = 2;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            int code = GetDisplayConfigBufferSizes(active, out uint n, out uint m);
            if (code != 0) throw new Win32Exception(code);
            var paths = new PathInfo[n];
            code = QueryDisplayConfig(active, ref n, paths, ref m, new Mode[m], 0);
            if (code == 122) continue;
            if (code != 0) throw new Win32Exception(code);
            return paths[..(int)n];
        }
        throw new IOException("Display topology unstable");
    }

    private static string GdiName(Key key)
    {
        var info = new SourceName { Type = 1, Size = (uint)Marshal.SizeOf<SourceName>(), Source = key, Name = "" };
        int code = DisplayConfigGetDeviceInfo(ref info);
        if (code != 0) throw new Win32Exception(code);
        return info.Name;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
    private struct MonitorName
    {
        public uint Type, Size;
        public Key Target;
        public uint Flags, Technology;
        public ushort Manufacturer, Product;
        public uint Connector;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Friendly;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DevicePath;
    }

    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref MonitorName target);

    internal static bool Eligible(bool primary, int targets, bool available, string? devicePath) =>
        !primary && targets == 1 && available && !string.IsNullOrWhiteSpace(devicePath);

    private static TargetName GetTargetName(Key key)
    {
        var info = new MonitorName { Type = 2, Size = (uint)Marshal.SizeOf<MonitorName>(), Target = key,
            Friendly = "", DevicePath = "" };
        int code = DisplayConfigGetDeviceInfo(ref info);
        if (code != 0) throw new Win32Exception(code);
        return new(info.Friendly, info.DevicePath);
    }

    private static T? ReadName<T>(Key key, Func<Key, T> read) where T : class
    {
        try { return read(key); }
        catch (Win32Exception) { return null; } // A single CCD endpoint can disappear mid-query.
    }

    // DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY (wingdi.h). Indirect wired does not imply USB.
    private static string Connector(int technology) => technology switch
    {
        5 => "HDMI",
        10 => "DP",
        11 => "eDP",
        15 => "Miracast",
        16 => "Непрямой проводной",
        17 => "Виртуальный",
        18 => "DP USB tunnel",
        _ => "Windows"
    };

    private static bool ValidBounds(Rectangle bounds) =>
        bounds.Width > 0 && bounds.Height > 0 &&
        (long)bounds.X + bounds.Width <= int.MaxValue && (long)bounds.Y + bounds.Height <= int.MaxValue &&
        !bounds.Contains(0, 0);

    internal static Match[] SelectRoutes(PathInfo[] paths, Desktop[] screens,
        Func<Key, string> sourceName, Func<Key, TargetName> targetName)
    {
        // Count every active branch before filtering. A failed target cannot turn a clone into a single display.
        var sources = paths.GroupBy(p => p.Source).ToLookup(g => ReadName(g.Key, sourceName), GdiNames);
        var desktops = screens.ToLookup(s => s.DeviceName, GdiNames);
        var targets = paths.Select(p => p.Target).Distinct().ToDictionary(k => k, k => ReadName(k, targetName));
        var devicePaths = paths.ToLookup(p => targets[p.Target]?.DevicePath, StringComparer.OrdinalIgnoreCase);
        var monitors = new List<Match>();
        for (int i = 0; i < screens.Length; i++)
        {
            var screen = screens[i];
            var bounds = screen.Bounds;
            if (string.IsNullOrWhiteSpace(screen.DeviceName) || !ValidBounds(bounds)
                || desktops[screen.DeviceName].Count() != 1) continue;
            var matches = sources[screen.DeviceName];
            if (matches.Count() != 1) continue;
            var routes = matches.Single();
            var path = routes.First();
            var info = targets[path.Target];
            if (info == null || !Eligible(screen.Primary, routes.Count(), path.Available != 0, info.DevicePath)
                || devicePaths[info.DevicePath].Count() != 1 || path.Rotation is < 1 or > 4) continue;
            string name = string.IsNullOrWhiteSpace(info.Friendly) ? "Монитор" : info.Friendly.Trim();
            monitors.Add(new(i, DisplayChoice.KeyFor("win", info.DevicePath), name,
                $"{Connector(path.Technology)} · {bounds.Width} × {bounds.Height}", path.Rotation));
        }
        return monitors.ToArray();
    }

    internal static DisplayMonitor[] Discover()
    {
        var paths = Paths();
        var screens = Screen.AllScreens;
        var desktops = screens.Select(Desktop.From).ToArray();
        return SelectRoutes(paths, desktops, GdiName, GetTargetName)
            .Select(m => new DisplayMonitor(m.Key, m.Name, m.Details, screens[m.ScreenIndex], m.Rotation)).ToArray();
    }
}
