using System.Runtime.InteropServices;

namespace JungleScreen.Scenes;

internal sealed class WindowsSignals : IDisposable
{
    private readonly WindowsCpuLoad cpu = new();
    private bool enabled;
    internal void SetHardware(bool value)
    {
        if (enabled == value) return;
        if (value) HardwareReadings.Subscribe();
        else HardwareReadings.Unsubscribe();
        enabled = value;
    }

    internal static Dictionary<string, double?> Simulate(double percent) =>
        Catalog.Signals.ToDictionary(x => x.Key, x => (double?)(x.Value.DefaultHigh * percent / 100));

    internal Dictionary<string, double?> Read()
    {
        Memory memory = new() { Length = (uint)Marshal.SizeOf<Memory>() };
        bool valid = GlobalMemoryStatusEx(ref memory) && memory.Physical > 0 && memory.Available <= memory.Physical;
        var result = Catalog.Signals.Keys.ToDictionary(k => k, _ => (double?)null);
        result["cpu.load"] = cpu.Sample();
        result["ram.load"] = valid ? (memory.Physical - memory.Available) * 100d / memory.Physical : null;
        result["ram.free"] = valid ? memory.Available / 1073741824d : null;
        if (enabled) HardwareReadings.CopyTo(result);
        return result;
    }

    public void Dispose() { SetHardware(false); cpu.Dispose(); }

    [StructLayout(LayoutKind.Sequential)]
    private struct Memory
    {
        public uint Length, Load;
        public ulong Physical, Available, PageFile, AvailablePageFile, Virtual, AvailableVirtual, Extended;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref Memory memory);
}
