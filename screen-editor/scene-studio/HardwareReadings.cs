using System.Diagnostics;
using LibreHardwareMonitor.Hardware;

namespace JungleScreen.Scenes;

// One poller for the active background and editor. No driver installation or fan control.
internal static class HardwareReadings
{
    private static readonly object Gate = new();
    private static int clients;
    private static Task? worker;
    private sealed record Snapshot(long Time, Dictionary<string, double?> Values);
    private static Snapshot? latest;

    internal static void Subscribe()
    {
        lock (Gate)
        {
            clients++;
            worker ??= Task.Run(Poll);
        }
    }

    internal static void Unsubscribe()
    {
        lock (Gate)
        {
            if (--clients == 0) Volatile.Write(ref latest, null);
        }
    }

    internal static void CopyTo(Dictionary<string, double?> result)
    {
        var current = Volatile.Read(ref latest);
        if (current == null || Stopwatch.GetElapsedTime(current.Time).TotalSeconds > 5) return;
        foreach (var (key, value) in current.Values) result[key] = value;
    }

    private static async Task Poll()
    {
        while (true)
        {
            var computer = new Computer { IsCpuEnabled = true, IsGpuEnabled = true };
            try
            {
                computer.Open();
                while (Volatile.Read(ref clients) > 0)
                {
                    var values = new Dictionary<string, double?>();
                    long start = Stopwatch.GetTimestamp();
                    foreach (var device in computer.Hardware)
                    {
                        try
                        {
                            foreach (var s in device.Sensors)
                                if (Key(device.HardwareType, s.SensorType, s.Name) != null) s.ResetMin();
                            device.Update();
                            foreach (var s in device.Sensors)
                            {
                                string? key = Key(device.HardwareType, s.SensorType, s.Name);
                                if (key == null || s.Min is not float value || !float.IsFinite(value)) continue;
                                double number = key == "cpu.freq" ? value / 1000d : value;
                                var spec = Catalog.Signals[key];
                                if (number < spec.Min || number > spec.Max || (number == 0 && key.EndsWith(".temp"))) continue;
                                values[key] = Math.Max(number, values.GetValueOrDefault(key) ?? 0);
                            }
                        }
                        catch (Exception ex) { Debug.WriteLine(ex.GetType().Name); }
                    }
                    lock (Gate)
                        if (clients > 0) Volatile.Write(ref latest, new Snapshot(start, values));
                    await Task.Delay(1500).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex.GetType().Name);
                await Task.Delay(5000).ConfigureAwait(false);
            }
            finally
            {
                try { computer.Close(); }
                catch (Exception ex) { Debug.WriteLine(ex.GetType().Name); }
            }
            lock (Gate)
            {
                if (clients > 0) continue;
                worker = null;
                return;
            }
        }
    }

    internal static string? Key(HardwareType device, SensorType type, string name)
    {
        if (device == HardwareType.Cpu)
            return type switch
            {
                SensorType.Temperature when name is "CPU Package" or "Core (Tdie)" or "Core (Tctl/Tdie)" => "cpu.temp",
                SensorType.Clock when name.StartsWith("Core #", StringComparison.Ordinal) => "cpu.freq",
                SensorType.Power when name == "CPU Package" => "cpu.watts",
                _ => null
            };
        if (device is not (HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)) return null;
        return type switch
        {
            SensorType.Temperature when name == "GPU Core" => "gpu.temp",
            SensorType.Load when name is "GPU Core" or "D3D 3D" => "gpu.load",
            SensorType.Fan => "gpu.fan",
            SensorType.Power when name is "GPU Package" or "GPU Board" or "GPU Power" => "gpu.watts",
            _ => null
        };
    }
}
