using System.Diagnostics;
using System.Globalization;

namespace JungleScreen;

// PresentMon Console 2.3.1 --v2_metrics --qpc_time. CPU start + display latency
// is a display timestamp in the same Windows QPC time domain as Stopwatch.
internal sealed class GameFrames(int pid)
{
    private static readonly long Second = Stopwatch.Frequency;
    internal static readonly long Freshness = 2 * Second;
    private readonly Dictionary<ulong, List<long>> chains = new();
    private ulong? selected;
    private long acceptAfter;
    private int count, process, address, start, latency, duration;

    internal bool InvalidHeader { get; private set; }

    internal void Read(string line, long now)
    {
        if (line.StartsWith("Application,ProcessID,", StringComparison.Ordinal))
        {
            string[] columns = line.Split(',');
            process = Array.IndexOf(columns, "ProcessID");
            address = Array.IndexOf(columns, "SwapChainAddress");
            start = Array.IndexOf(columns, "CPUStartQPC");
            latency = Array.IndexOf(columns, "DisplayLatency");
            duration = Array.IndexOf(columns, "DisplayedTime");
            InvalidHeader = process < 1 || address < 1 || start < 1 || latency < 1 || duration < 1;
            count = InvalidHeader ? 0 : columns.Length;
            if (InvalidHeader) Reset();
            return;
        }
        if (count == 0) return;

        // Only Application can contain unquoted commas. Read the metric fields from the right.
        ReadOnlySpan<char> row = line;
        ReadOnlySpan<char> id = default, chain = default, cpu = default, delay = default, display = default;
        for (int i = count - 1; i > 0; --i)
        {
            int comma = row.LastIndexOf(',');
            if (comma < 0) return;
            var field = row[(comma + 1)..];
            row = row[..comma];
            if (i == process) id = field;
            if (i == address) chain = field;
            if (i == start) cpu = field;
            if (i == latency) delay = field;
            if (i == duration) display = field;
        }
        var culture = CultureInfo.InvariantCulture;
        if (!int.TryParse(id, NumberStyles.None, culture, out int rowPid) || rowPid != pid ||
            !chain.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
            !ulong.TryParse(chain[2..], NumberStyles.AllowHexSpecifier, culture, out ulong key) ||
            !long.TryParse(cpu, NumberStyles.None, culture, out long qpc) || qpc <= 0 ||
            !double.TryParse(delay, NumberStyles.Float, culture, out double ms) || !(ms >= 0 && ms <= 60_000) ||
            !double.TryParse(display, NumberStyles.Float, culture, out double visible) ||
            !(visible > 0 && double.IsFinite(visible))) return;

        long offset = (long)Math.Round(ms * Second / 1000);
        if (qpc > long.MaxValue - offset) return;
        long at = qpc + offset;
        if (at < acceptAfter || at < now - Freshness || at > now + Second / 10) return;

        if (!chains.TryGetValue(key, out var frames))
        {
            if (chains.Count >= 64) return;
            chains.Add(key, frames = new());
        }
        if (frames.Count >= 8192) return;
        if (frames.Count == 0 || at > frames[^1]) frames.Add(at);
        else if (at < frames[^1])
        {
            int index = frames.BinarySearch(at);
            if (index < 0) frames.Insert(~index, at);
        }
    }

    internal void Reset(long after = 0)
    {
        chains.Clear();
        selected = null;
        acceptAfter = after;
    }

    internal (int? Fps, long Last) Sample(long now)
    {
        long latest = 0;
        foreach (var frames in chains.Values)
            latest = Math.Max(latest, frames[^1]);

        // Count distinct intervals on one recent swap chain. A frame from before
        // a pause cannot seed a new measurement after the old stream expires.
        int bestCount = 0;
        long bestSpan = 0, bestLast = 0;
        ulong? best = null;
        foreach (var (key, frames) in chains)
        {
            long last = frames[^1];
            if (now - last > Freshness)
            {
                chains.Remove(key);
                continue;
            }
            int first = frames.BinarySearch(last - Second);
            if (first < 0) first = ~first;
            if (first > 0) frames.RemoveRange(0, first);
            long span = last - frames[0];
            if (latest - last > Second / 2 || span < Second * 3 / 4) continue;
            if (frames.Count < bestCount ||
                (frames.Count == bestCount && (best == selected || (key != selected && last <= bestLast))))
                continue;
            best = key;
            bestLast = last;
            bestCount = frames.Count;
            bestSpan = span;
        }

        if (best == null) return default;
        selected = best;
        return ((int)Math.Round((bestCount - 1) * (double)Second / bestSpan, MidpointRounding.AwayFromZero), bestLast);
    }
}
