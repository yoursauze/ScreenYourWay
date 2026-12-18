using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.PawnIo;

namespace JungleScreen;

internal sealed class PawnIoTemperature : IDisposable
{
    private const string Source = "LibreHardwareMonitor / PawnIO";
    private const int MissesBeforeRetry = 3;
    private static readonly TimeSpan ReadingLifetime = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);

    private Computer? computer;
    private int consecutiveMisses;
    private long failedAt;
    private TemperatureSample unavailable;

    public TemperatureSample Read()
    {
        if (failedAt != 0 && Stopwatch.GetElapsedTime(failedAt) < RetryInterval)
            return unavailable;

        try
        {
            if (computer is null)
            {
                if (!PawnIo.IsInstalled)
                    return RetryLater("драйвер не установлен");

                computer = new Computer { IsCpuEnabled = true };
                computer.Open();
            }

            var (temperature, clock) = ReadFresh(computer);
            if (temperature is not null)
            {
                consecutiveMisses = 0;
                failedAt = 0;
                return new TemperatureSample(temperature, Source, ReadingLifetime, clock);
            }

            return ++consecutiveMisses < MissesBeforeRetry
                ? new TemperatureSample(null, Source + ": нет свежего замера CPU")
                : RetryLater("датчик недоступен, проверьте поддержку CPU и доступ к драйверу");
        }
        catch (Exception error) when (IsProviderFailure(error))
        {
            return RetryLater(IsAccessDenied(error) ? "нет доступа к драйверу" : "ошибка датчика CPU");
        }
    }

    private static (double? Temperature, double? Clock) ReadFresh(Computer computer)
    {
        double? highest = null;
        double? clock = null;
        foreach (IHardware hardware in computer.Hardware)
        {
            if (hardware.HardwareType != HardwareType.Cpu)
                continue;

            foreach (ISensor sensor in hardware.Sensors)
            {
                if (IsCoreClock(sensor) || (sensor.SensorType == SensorType.Temperature && TemperatureRank(sensor.Name) != 0))
                    sensor.ResetMin();
            }

            // Version 0.9.6 can keep Value through a failed read. Min is empty after ResetMin
            // and fills only after a new successful assignment during Update.
            hardware.Update();
            double? package = null;
            int bestRank = 0;
            foreach (ISensor sensor in hardware.Sensors)
            {
                if (IsCoreClock(sensor) && sensor.Min is float mhz && float.IsFinite(mhz) && mhz is >= 100 and <= 10000)
                    clock = Math.Max(mhz, clock ?? 0);
                if (sensor.SensorType != SensorType.Temperature ||
                    sensor.Min is not float value || !float.IsFinite(value) || value is <= 0 or > 130)
                    continue;

                int rank = TemperatureRank(sensor.Name);
                if (rank > bestRank || (rank != 0 && rank == bestRank && value > package))
                {
                    package = value;
                    bestRank = rank;
                }
            }

            if (package is double celsius && (highest is null || celsius > highest))
                highest = celsius;
        }
        return (highest, clock);
    }

    private static bool IsCoreClock(ISensor sensor) =>
        sensor.SensorType == SensorType.Clock &&
        sensor.Name.StartsWith("Core #", StringComparison.Ordinal) &&
        int.TryParse(sensor.Name.AsSpan("Core #".Length), out _);

    internal static int TemperatureRank(string name) => name switch
    {
        "Core (Tdie)" => 3,
        "Core (Tctl/Tdie)" => 2,
        "CPU Package" => 1,
        _ => 0
    };

    private TemperatureSample RetryLater(string reason)
    {
        Close();
        failedAt = Stopwatch.GetTimestamp();
        unavailable = new TemperatureSample(null, Source + ": " + reason);
        return unavailable;
    }

    public void Dispose() => Close();

    public void Close()
    {
        Computer? previous = computer;
        computer = null;
        consecutiveMisses = 0;
        try
        {
            previous?.Close();
        }
        catch (Exception error) when (IsProviderFailure(error))
        {
            // Provider failures while closing should not interrupt the display.
        }
    }

    private static bool IsAccessDenied(Exception error) => error switch
    {
        UnauthorizedAccessException or SecurityException or Win32Exception { NativeErrorCode: 5 } => true,
        TypeInitializationException { InnerException: { } inner } => IsAccessDenied(inner),
        _ => false
    };

    private static bool IsProviderFailure(Exception error) => error is UnauthorizedAccessException or SecurityException or
        Win32Exception or IOException or TypeInitializationException or InvalidOperationException or
        NullReferenceException or TimeoutException;
}
