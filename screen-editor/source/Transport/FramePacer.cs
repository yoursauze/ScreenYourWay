using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace JungleScreen;

internal sealed class FramePacer : IDisposable
{
    private const uint HighResolution = 0x00000002;
    private const uint TimerAccess = 0x00100002; // SYNCHRONIZE | TIMER_MODIFY_STATE
    private readonly TimerHandle? timer;

    public FramePacer()
    {
        var handle = CreateWaitableTimerExW(0, null, HighResolution, TimerAccess);
        if (handle.IsInvalid)
            handle.Dispose();
        else
            timer = new TimerHandle(handle);
    }

    public bool IsHighResolution => timer is not null;

    // Dedicated renderer only. Do not mix synchronous and asynchronous waits on one timer.
    private WaitHandle[]? renderWait;
    internal void Wait(TimeSpan interval, WaitHandle stop)
    {
        long due = -interval.Ticks;
        if (due >= 0)
            return;
        if (timer is null || !SetWaitableTimer(timer.SafeWaitHandle, in due, 0, 0, 0, false))
        {
            stop.WaitOne(interval);
            return;
        }
        renderWait ??= [stop, timer];
        renderWait[0] = stop;
        WaitHandle.WaitAny(renderWait);
    }

    public async Task WaitAsync(TimeSpan interval, CancellationToken token)
    {
        var due = -interval.Ticks;
        if (timer is null || !SetWaitableTimer(timer.SafeWaitHandle, in due, 0, 0, 0, false))
        {
            await Task.Delay(interval, token).ConfigureAwait(false);
            return;
        }

        var signalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = ThreadPool.RegisterWaitForSingleObject(timer,
            static (state, _) => ((TaskCompletionSource)state!).TrySetResult(),
            signalled, Timeout.Infinite, executeOnlyOnce: true);
        try
        {
            using var cancellation = token.Register(static state => ((TaskCompletionSource)state!).TrySetCanceled(), signalled);
            await signalled.Task.ConfigureAwait(false);
        }
        finally
        {
            wait.Unregister(null);
        }
    }

    public void Dispose() => timer?.Dispose();

    private sealed class TimerHandle : WaitHandle
    {
        public TimerHandle(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, in long dueTime, int period, nint completion, nint argument,
        [MarshalAs(UnmanagedType.Bool)] bool resume);
}
