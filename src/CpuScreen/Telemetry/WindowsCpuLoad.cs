using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace CpuScreen.Telemetry;

internal sealed class WindowsCpuLoad : IDisposable
{
    private const uint PdhFormatDouble = 0x00000200;
    private readonly bool multipleGroups = GetActiveProcessorGroupCount() > 1;
    private nint query;
    private nint counter;
    private CpuTimes? previous;

    public WindowsCpuLoad()
    {
        // GetSystemTimes sees only its calling processor group on machines with more than 64 logical processors.
        if (!multipleGroups || PdhOpenQueryW(null, 0, out nint openedQuery) != 0)
            return;

        query = openedQuery;
        if (PdhAddEnglishCounterW(query, @"\Processor Information(_Total)\% Processor Time", 0, out counter) != 0)
            Dispose();
    }

    public string Name => multipleGroups ? "Windows PDH" : "Windows GetSystemTimes";
    public string Unavailable => multipleGroups && counter == 0
        ? "Windows PDH: общий счётчик недоступен"
        : "Windows: ожидание двух замеров";

    public double? Sample()
    {
        if (multipleGroups)
            return ReadPdh();

        CpuTimes? current = ReadCpuTimes();
        double? load = previous is { } prior && current is { } next ? GetBusyPercent(prior, next) : null;
        previous = current;
        return load;
    }

    internal static double? GetBusyPercent(CpuTimes previous, CpuTimes current)
    {
        if (current.Idle < previous.Idle || current.Kernel < previous.Kernel || current.User < previous.User)
            return null;

        ulong idle = current.Idle - previous.Idle;
        double total = (double)(current.Kernel - previous.Kernel) + (current.User - previous.User);
        // Windows already includes idle time in the kernel counter.
        return total > 0 && idle <= total ? (total - idle) / total * 100 : null;
    }

    private static CpuTimes? ReadCpuTimes()
    {
        if (!GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user))
            return null;

        return new CpuTimes(ToTicks(idle), ToTicks(kernel), ToTicks(user));
    }

    private static ulong ToTicks(FILETIME time) => ((ulong)(uint)time.dwHighDateTime << 32) | (uint)time.dwLowDateTime;

    private double? ReadPdh()
    {
        if (counter == 0 || PdhCollectQueryData(query) != 0 ||
            PdhGetFormattedCounterValue(counter, PdhFormatDouble, 0, out PdhCounterValue formatted) != 0 ||
            formatted.Status > 1 || !double.IsFinite(formatted.Value) || formatted.Value is < 0 or > 100)
            return null;

        return formatted.Value;
    }

    public void Dispose()
    {
        if (query == 0)
            return;

        PdhCloseQuery(query);
        query = 0;
        counter = 0;
    }

    internal readonly record struct CpuTimes(ulong Idle, ulong Kernel, ulong User);

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhCounterValue
    {
        public uint Status;
        public double Value;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern ushort GetActiveProcessorGroupCount();

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int PdhOpenQueryW(string? source, nuint userData, out nint query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int PdhAddEnglishCounterW(nint query, string path, nuint userData, out nint counter);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern int PdhCollectQueryData(nint query);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern int PdhGetFormattedCounterValue(nint counter, uint format, nint type,
        out PdhCounterValue value);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern int PdhCloseQuery(nint query);
}
