using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace JungleScreen;

// One background scan for all application rules. No process handles, window titles,
// executable paths or command lines are needed to match a running image.
internal sealed class TriggerProcesses : IDisposable
{
    private const int IntervalMs = 500;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly object gate = new();
    private readonly Timer timer;
    private readonly Func<SafeFileHandle> openSnapshot;
    private Dictionary<string, string> watched = new(Names);
    private volatile FrozenSet<string> running = FrozenSet<string>.Empty;
    private bool scanning, disposed;

    internal TriggerProcesses() : this(OpenSnapshot) { }
    internal TriggerProcesses(Func<SafeFileHandle> openSnapshot)
    {
        this.openSnapshot = openSnapshot;
        timer = new Timer(Poll, null, Timeout.Infinite, Timeout.Infinite);
    }
    internal IReadOnlySet<string> Running => running;

    internal void Watch(string[] names)
    {
        var next = new Dictionary<string, string>(Names);
        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            string key = name.Trim();
            if (key.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) key = key[..^4];
            if (key.Length != 0) next.TryAdd(key + ".exe", key);
        }

        lock (gate)
        {
            if (disposed || (next.Count == watched.Count && next.Keys.All(watched.ContainsKey))) return;
            watched = next;
            // Drop removed names immediately without restarting other active rules.
            running = next.Values.Where(running.Contains).ToFrozenSet(Names);
            if (!scanning) timer.Change(next.Count == 0 ? Timeout.Infinite : 0, Timeout.Infinite);
        }
    }

    private void Poll(object? _)
    {
        Dictionary<string, string> request;
        lock (gate)
        {
            if (disposed || scanning || watched.Count == 0) return;
            scanning = true;
            request = watched;
        }

        var found = Scan(request);
        lock (gate)
        {
            scanning = false;
            if (disposed || watched.Count == 0) return;
            // A reconfiguration can finish while Toolhelp is walking the old snapshot.
            bool current = ReferenceEquals(request, watched);
            if (current && found != null && !running.SetEquals(found)) running = found.ToFrozenSet(Names);
            timer.Change(current ? IntervalMs : 0, Timeout.Infinite);
        }
    }

    internal static SafeFileHandle OpenSnapshot() => CreateToolhelp32Snapshot(0x02, 0);

    // Null means the snapshot is incomplete. Only a successful empty scan confirms exit.
    private HashSet<string>? Scan(Dictionary<string, string> names)
    {
        const int noMoreFiles = 18;
        var found = new HashSet<string>(Names);
        using var snapshot = openSnapshot();
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (snapshot.IsInvalid || !ProcessIdToSessionId((uint)Environment.ProcessId, out uint ownSession)
            || !Process32FirstW(snapshot, ref entry)) return null;
        do
        {
            if (entry.FileName != null && names.TryGetValue(entry.FileName, out string? key) &&
                ProcessIdToSessionId(entry.ProcessId, out uint session) && session == ownSession)
            {
                found.Add(key);
                if (found.Count == names.Count) return found;
            }
        } while (Process32NextW(snapshot, ref entry));
        return Marshal.GetLastPInvokeError() == noMoreFiles ? found : null;
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            running = FrozenSet<string>.Empty;
            timer.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        internal uint Size, Usage, ProcessId;
        internal nuint DefaultHeap;
        internal uint Module, Threads, ParentId;
        internal int BasePriority;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string? FileName;
    }

    [DllImport("kernel32.dll")] private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll")] private static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(uint pid, out uint session);
}
