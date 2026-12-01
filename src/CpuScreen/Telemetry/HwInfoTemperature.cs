using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace CpuScreen.Telemetry;

internal static class HwInfoTemperature
{
    private const string SensorKey = @"SOFTWARE\HWiNFO64\VSB";
    private static readonly TimeSpan MaximumAge = TimeSpan.FromSeconds(15);
    private static readonly string[] ProcessNames = ["HWiNFO64", "HWiNFO", "HWiNFOARM64"];

    internal readonly record struct SensorReading(string Group, string Label, string? Raw, string? Formatted);

    internal static TemperatureSample Read()
    {
        RegistryReading? reading = ReadHive(Registry.CurrentUser) ?? ReadHive(Registry.LocalMachine);
        if (reading is not { } valid)
            return new TemperatureSample(null, "HWiNFO VSB: нет свежего датчика CPU");

        if (!PublisherIsRunning())
            return new TemperatureSample(null, "HWiNFO VSB: приложение не запущено");

        TimeSpan validFor = valid.ExpiresAtUtc - DateTime.UtcNow;
        return validFor > TimeSpan.Zero
            ? new TemperatureSample(valid.Celsius, "HWiNFO VSB", validFor)
            : new TemperatureSample(null, "HWiNFO VSB: показание устарело");
    }

    private static RegistryReading? ReadHive(RegistryKey hive)
    {
        try
        {
            using RegistryKey? key = hive.OpenSubKey(SensorKey, writable: false);
            if (key is null ||
                RegQueryInfoKeyW(key.Handle, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, out long lastWrite) != 0 ||
                !IsFresh(lastWrite, DateTime.UtcNow))
                return null;

            var sensors = new List<SensorReading>();
            foreach (string name in key.GetValueNames())
            {
                if (!name.StartsWith("Label", StringComparison.OrdinalIgnoreCase) ||
                    !int.TryParse(name.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out _))
                    continue;

                string index = name[5..];
                if (key.GetValue(name) is not string label || key.GetValue("Sensor" + index) is not string group ||
                    Rank(group, label) == 0)
                    continue;

                sensors.Add(new SensorReading(group, label, key.GetValue("ValueRaw" + index) as string,
                    key.GetValue("Value" + index) as string));
            }
            return Select(sensors) is { } celsius
                ? new RegistryReading(celsius, DateTime.FromFileTimeUtc(lastWrite) + MaximumAge)
                : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    internal static double? Select(IEnumerable<SensorReading> sensors)
    {
        double? selected = null;
        int bestRank = 0;
        foreach (SensorReading sensor in sensors)
        {
            int rank = Rank(sensor.Group, sensor.Label);
            if (rank == 0 || rank < bestRank || !TryReadCelsius(sensor, out double celsius))
                continue;

            if (rank > bestRank || celsius > selected)
            {
                selected = celsius;
                bestRank = rank;
            }
        }
        return selected;
    }

    private static int Rank(string name, string labelText)
    {
        ReadOnlySpan<char> group = name.AsSpan().Trim();
        int prefixLength = group.StartsWith("CPU [#", StringComparison.OrdinalIgnoreCase) ? "CPU [#".Length
            : group.StartsWith("ЦП [#", StringComparison.OrdinalIgnoreCase) ? "ЦП [#".Length : 0;
        int end = group.IndexOf("]:", StringComparison.Ordinal);
        if (prefixLength == 0 || end <= prefixLength ||
            !int.TryParse(group[prefixLength..end], NumberStyles.None, CultureInfo.InvariantCulture, out _))
            return 0;

        ReadOnlySpan<char> processor = group[(end + 2)..].TrimStart();
        bool amd = processor.StartsWith("AMD ", StringComparison.OrdinalIgnoreCase);
        bool intel = processor.StartsWith("Intel ", StringComparison.OrdinalIgnoreCase);
        ReadOnlySpan<char> label = labelText.AsSpan().Trim();
        if (amd)
        {
            if (label.Equals("CPU Die (average)", StringComparison.OrdinalIgnoreCase) ||
                label.Equals("Кристалл ЦП (среднее)", StringComparison.OrdinalIgnoreCase))
                return 3;
            if (label.Equals("CPU (Tctl/Tdie)", StringComparison.OrdinalIgnoreCase) ||
                label.Equals("ЦП (Tctl/Tdie)", StringComparison.OrdinalIgnoreCase))
                return 2;
        }

        return (amd || intel) &&
            (label.Equals("CPU Package", StringComparison.OrdinalIgnoreCase) ||
             label.Equals("Пакет ЦП", StringComparison.OrdinalIgnoreCase)) ? 1 : 0;
    }

    private static bool TryReadCelsius(SensorReading sensor, out double celsius)
    {
        celsius = 0;
        ReadOnlySpan<char> formatted = sensor.Formatted.AsSpan().Trim();
        // The raw field has no unit. Only use it after identifying a valid Celsius display value.
        if (formatted.EndsWith("°C", StringComparison.OrdinalIgnoreCase))
            formatted = formatted[..^2];
        else if (formatted.EndsWith("℃", StringComparison.Ordinal))
            formatted = formatted[..^1];
        else
            return false;

        if (!TryNumber(formatted, out double displayValue))
            return false;

        celsius = TryNumber(sensor.Raw.AsSpan(), out double rawValue) ? rawValue : displayValue;
        return true;
    }

    private static bool TryNumber(ReadOnlySpan<char> value, out double temperature)
    {
        value = value.Trim();
        bool parsed = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out temperature) ||
            double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out temperature);
        if (!parsed && value.Contains(',') && !value.Contains('.'))
            parsed = double.TryParse(value.ToString().Replace(',', '.'), NumberStyles.Float,
                CultureInfo.InvariantCulture, out temperature);

        return parsed && double.IsFinite(temperature) && temperature is > 0 and <= 130;
    }

    internal static bool IsFresh(long lastWrite, DateTime now)
    {
        long current = now.ToFileTimeUtc();
        return lastWrite > 0 && lastWrite <= current && current - lastWrite <= MaximumAge.Ticks;
    }

    private static bool PublisherIsRunning()
    {
        foreach (string name in ProcessNames)
        {
            Process[] matches = Process.GetProcessesByName(name);
            foreach (Process match in matches)
                match.Dispose();
            if (matches.Length > 0)
                return true;
        }
        return false;
    }

    private readonly record struct RegistryReading(double Celsius, DateTime ExpiresAtUtc);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern int RegQueryInfoKeyW(SafeRegistryHandle key, nint className, nint classNameLength,
        nint reserved, nint subKeyCount, nint maxSubKeyLength, nint maxClassLength, nint valueCount,
        nint maxValueNameLength, nint maxValueLength, nint securityDescriptorLength, out long lastWrite);
}
