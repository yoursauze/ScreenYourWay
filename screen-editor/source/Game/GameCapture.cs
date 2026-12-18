using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;

namespace JungleScreen;

internal enum GameSignal { Idle, Measuring, Live, Paused, Missing, Unavailable, Denied, Demo }
internal readonly record struct GameReading(string? Name, GameSignal Signal, int? Fps = null, long Last = 0);

// One capture per stable process identity. Only the monitor worker owns the
// child and file handle. Its pipe callbacks never touch the render thread.
internal sealed class GameCapture : IDisposable
{
    internal const string Executable = "PresentMon-2.3.1-x64.exe";
    internal const string Digest = "364E5D98D4D134BD54DD25C22ED2CA2F4883F8BC3ED6502BEE0C151E3436D30C";

    private readonly string path;
    private readonly string session = $"ScreenEditor-Game-{Guid.NewGuid():N}";
    private readonly GameFrames frames;
    private FileStream? source;
    private Process? child;
    private volatile bool denied;
    private bool wasFocused = true;
    private GameSignal state = GameSignal.Measuring;
    private long started;

    internal GameCapture(GameIdentity identity)
        : this(identity, Path.Combine(AppContext.BaseDirectory, "presentmon", Executable), Digest) { }

    internal GameCapture(GameIdentity identity, string executable, string sha256)
    {
        path = Path.GetFullPath(executable);
        frames = new(identity.Pid);
        try
        {
            // Keep the verified image open without write/delete sharing through trace cleanup.
            source = File.OpenRead(path);
            if (Convert.ToHexString(SHA256.HashData(source)) != sha256 || !GameWindowProbe.IsAlive(identity))
            {
                state = GameSignal.Unavailable;
                return;
            }

            started = Stopwatch.GetTimestamp();
            child = Start("--process_id", identity.Pid.ToString(CultureInfo.InvariantCulture),
                "--output_stdout", "--v2_metrics", "--qpc_time", "--exclude_dropped",
                "--terminate_on_proc_exit", "--no_track_gpu", "--no_track_input");
            child.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not string line) return;
                lock (frames) frames.Read(line, Stopwatch.GetTimestamp());
            };
            child.ErrorDataReceived += (_, e) =>
            {
                if (e.Data?.Contains("access denied", StringComparison.OrdinalIgnoreCase) == true)
                    denied = true;
            };
            child.BeginOutputReadLine();
            child.BeginErrorReadLine();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            state = GameSignal.Missing;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or Win32Exception { NativeErrorCode: 5 or 740 })
        {
            state = GameSignal.Denied;
        }
        catch (Exception e) when (IsSourceError(e))
        {
            state = GameSignal.Unavailable;
        }
        finally
        {
            if (state != GameSignal.Measuring) Dispose();
        }
    }

    internal GameReading Read(string name, bool focused)
    {
        if (!focused || !wasFocused)
        {
            started = Stopwatch.GetTimestamp();
            lock (frames) frames.Reset(started);
            wasFocused = focused;
            if (!focused) return new(name, GameSignal.Paused);
        }
        if (denied) return new(name, GameSignal.Denied);
        if (child == null) return new(name, state);
        if (child.HasExited) return new(name, GameSignal.Unavailable);

        long now = Stopwatch.GetTimestamp();
        lock (frames)
        {
            var (fps, last) = frames.Sample(now);
            if (fps != null) return new(name, GameSignal.Live, fps, last);
            if (frames.InvalidHeader || now - started > GameFrames.Freshness)
                return new(name, GameSignal.Unavailable);
            return new(name, GameSignal.Measuring);
        }
    }

    private Process Start(params string[] args)
    {
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(path)!
        };
        info.ArgumentList.Add("--session_name");
        info.ArgumentList.Add(session);
        foreach (string arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new InvalidOperationException("PresentMon");
    }

    private static bool IsSourceError(Exception e) =>
        e is IOException or InvalidOperationException or Win32Exception or UnauthorizedAccessException
            or NotSupportedException or System.Security.Cryptography.CryptographicException;

    private static void StopChild(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill();
            if (!process.WaitForExit(1500))
                Trace.TraceWarning("Timeout waiting for the PresentMon helper.");
        }
        catch (Exception e) when (IsSourceError(e))
        {
            Trace.TraceWarning("Could not confirm PresentMon helper exit.");
        }
    }

    public void Dispose()
    {
        try
        {
            if (child == null || (child.HasExited && child.ExitCode == 0)) return;
            // A forced exit alone can orphan an ETW trace. Only ever close this instance's GUID.
            StopChild(child);
            using var cleanup = Start("--terminate_existing_session");
            if (!cleanup.WaitForExit(2000)) StopChild(cleanup);
            else if (cleanup.ExitCode != 0 && !denied)
                Trace.TraceWarning("PresentMon trace cleanup returned code {0}.", cleanup.ExitCode);
        }
        catch (Exception e) when (IsSourceError(e))
        {
            Trace.TraceWarning("Could not confirm PresentMon trace cleanup.");
        }
        finally
        {
            child?.Dispose();
            child = null;
            source?.Dispose();
            source = null;
        }
    }
}
