using System.ComponentModel;
using System.Runtime.InteropServices;
using Screen = System.Windows.Forms.Screen;
namespace JungleScreen;

internal sealed record DisplayMonitor(string Key, string Name, string Details, Screen Screen, uint Rotation)
{
    internal bool SameRoute(DisplayMonitor other) => Key == other.Key && Rotation == other.Rotation
        && Screen.DeviceName == other.Screen.DeviceName && Screen.Bounds == other.Screen.Bounds;
}


internal static class MonitorCatalog
{
    // CCD structures for the x64 Windows SDK. No SetDisplayConfig, handles or device IO.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct Key { public long Adapter; public uint Id; }

    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct PathInfo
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

    internal static DisplayMonitor[] Discover()
    {
        var routes = Paths().ToLookup(p => GdiName(p.Source), StringComparer.OrdinalIgnoreCase);
        var monitors = new List<DisplayMonitor>();
        foreach (var screen in Screen.AllScreens)
        {
            var paths = routes[screen.DeviceName].ToArray();
            if (screen.Primary || paths.Length != 1 || screen.Bounds.Contains(0, 0)) continue;
            var path = paths[0];
            var info = new MonitorName { Type = 2, Size = (uint)Marshal.SizeOf<MonitorName>(), Target = path.Target,
                Friendly = "", DevicePath = "" };
            int code = DisplayConfigGetDeviceInfo(ref info);
            if (code != 0) continue;
            if (!Eligible(screen.Primary, paths.Length, path.Available != 0, info.DevicePath)) continue;
            string connector = path.Technology switch { 5 => "HDMI", 10 => "DP", 16 => "USB", _ => "Windows" };
            string name = string.IsNullOrWhiteSpace(info.Friendly) ? "Монитор" : info.Friendly.Trim();
            var bounds = screen.Bounds;
            if (bounds.Width < 1 || bounds.Height < 1 || path.Rotation is < 1 or > 4) continue;
            monitors.Add(new(DisplayChoice.KeyFor("win", info.DevicePath), name,
                $"{connector} · {bounds.Width} × {bounds.Height}", screen, path.Rotation));
        }
        return monitors.Where(m => monitors.Count(n => n.Key == m.Key) == 1).ToArray();
    }
}
