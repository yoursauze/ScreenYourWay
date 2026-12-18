using System.Windows.Threading;

namespace JungleScreen;

// Single render producer. Never block it on WPF or on a slow output.
// Notifications carry no bitmaps. CopyLatest always rechecks the number and preview filter.
internal sealed class FrameNotifications
{
    private readonly SemaphoreSlim output = new(0, 1);
    internal event Action? Published;

    internal void Notify(bool committed)
    {
        if (committed && output.CurrentCount == 0)
            output.Release();
        Published?.Invoke();
    }

    // Only called after a miss. A pending notification can be stale, so callers retry CopyLatest.
    // The timeout keeps the transport servicing keep-alives even if rendering stalls.
    internal Task<bool> WaitForOutputAsync(TimeSpan timeout, CancellationToken token) =>
        output.WaitAsync(timeout, token);
}

internal sealed class PreviewDispatch(Dispatcher dispatcher, Action tick)
{
    private int queued;
    internal volatile bool Enabled = true;

    internal void Request()
    {
        if (!Enabled || dispatcher.HasShutdownStarted || Interlocked.Exchange(ref queued, 1) != 0)
            return;
        dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)Present);
    }

    private void Present()
    {
        Volatile.Write(ref queued, 0);
        if (Enabled)
            tick();
    }
}
