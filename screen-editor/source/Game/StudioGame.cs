using System.Diagnostics;
using System.Drawing;

namespace JungleScreen;

internal sealed class StudioGame : IDisposable
{
    // Every re-enable gets a new identity, even when two toggles fall between polls.
    private sealed class CaptureRequest { }
    private sealed record Snapshot(GameReading Value, long Updated, CaptureRequest? Request);
    private sealed class Run(bool captureFps)
    {
        internal readonly CancellationTokenSource Stop = new();
        internal volatile CaptureRequest? Request = captureFps ? new() : null;
        internal volatile Snapshot? Latest;
    }

    private readonly bool demo;
    private readonly Func<GameTarget?, GameObservation> observe;
    private readonly Func<GameIdentity, GameCapture> open;
    private readonly GameWidget widget = new();
    private readonly object lifecycle = new();
    private volatile Run? active;
    private Task worker = Task.CompletedTask;
    private bool disposed;

    internal StudioGame(bool demo) : this(demo, GameWindowProbe.Read, id => new GameCapture(id)) { }

    internal StudioGame(bool demo, Func<GameTarget?, GameObservation> observe, Func<GameIdentity, GameCapture> open)
    {
        this.demo = demo;
        this.observe = observe;
        this.open = open;
    }

    internal bool Detected => Reading.Name != null;
    internal void EnsureDetection()
    {
        if (active == null) SetEnabled(true, false);
    }
    internal string DemoName { get; set; } = "Drift City";

    internal GameReading Reading
    {
        get
        {
            Run? run = active;
            if (run == null) return default;
            if (demo) return new(DemoName, GameSignal.Demo, run.Request != null ? 144 : null);
            Snapshot? sample = run.Latest;
            long now = Stopwatch.GetTimestamp();
            if (sample == null || now - sample.Updated > GameFrames.Freshness) return default;
            var value = sample.Value;
            if (run.Request is not { } current) return new(value.Name, GameSignal.Paused);
            if (sample.Request != current) return new(value.Name, GameSignal.Measuring);
            return value.Fps != null && now - value.Last > GameFrames.Freshness
                ? new(value.Name, GameSignal.Unavailable) : value;
        }
    }

    internal void Draw(Bitmap frame, Rectangle bounds)
    {
        if (active?.Request != null) widget.Draw(frame, bounds, Reading);
    }

    internal void SetEnabled(bool enabled) => SetEnabled(enabled, captureFps: true);

    internal void SetEnabled(bool enabled, bool captureFps)
    {
        var current = active;
        if (current == null ? !enabled : enabled && captureFps == (current.Request != null)) return;
        lock (lifecycle)
        {
            if (disposed) return;
            if (!enabled)
            {
                Disable();
                return;
            }
            if (active is { } running)
            {
                if (captureFps != (running.Request != null))
                {
                    running.Request = captureFps ? new() : null;
                    if (!captureFps) widget.Clear();
                }
                return;
            }
            var run = new Run(captureFps);
            active = run;
            if (demo) return;

            // A rapid re-enable must not start a second helper before the first one has stopped.
            Task previous = worker;
            worker = Task.Run(async () =>
            {
                await previous.ConfigureAwait(false);
                await WatchAsync(run).ConfigureAwait(false);
            });
        }
    }

    private void Disable()
    {
        if (active is not { } run) return;
        active = null;
        widget.Clear();
        worker = RetireAsync(worker, run.Stop);
    }

    private static async Task RetireAsync(Task previous, CancellationTokenSource stop)
    {
        using (stop)
            await Task.WhenAll(previous, stop.CancelAsync()).ConfigureAwait(false);
    }

    private async Task WatchAsync(Run run)
    {
        var selection = new GameSelection();
        var token = run.Stop.Token;
        GameCapture? capture = null;
        CaptureRequest? capturing = null;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var old = selection.Current;
                var sample = observe(old);
                selection.Observe(sample, Environment.TickCount64);
                GameTarget? game = selection.Current;
                var request = run.Request;
                if (old?.Identity != game?.Identity || request != capturing)
                {
                    run.Latest = game == null ? null : new(new(game.Name, GameSignal.Measuring), Stopwatch.GetTimestamp(), request);
                    capture?.Dispose();
                    capture = null;
                    capturing = request;
                }

                if (game != null)
                {
                    bool focused = game.Identity == sample.Foreground?.Identity;
                    if (capture == null && focused && request != null && request == run.Request && !token.IsCancellationRequested)
                        capture = open(game.Identity);
                    var reading = capture?.Read(game.Name, focused) ?? new(game.Name, GameSignal.Paused);
                    run.Latest = new(reading, Stopwatch.GetTimestamp(), request);
                }
                await Task.Delay(500, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException
            or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Trace.TraceWarning("Game monitoring unavailable ({0}).", e.GetType().Name);
        }
        finally
        {
            run.Latest = null;
            capture?.Dispose();
        }
    }

    public void Dispose()
    {
        lock (lifecycle)
        {
            if (disposed) return;
            disposed = true;
            Disable();
        }
        worker.GetAwaiter().GetResult();
        widget.Dispose();
    }
}
