using System.Diagnostics;

namespace JungleScreen;

internal readonly record struct CpuReading(double? TemperatureC, double? LoadPercent, double? FrequencyMhz = null);

internal readonly record struct CpuTelemetryStatus(
    CpuReading Reading, string TemperatureSource, string LoadSource);

internal readonly record struct TemperatureSample(double? Celsius, string Source, TimeSpan ValidFor = default,
    double? FrequencyMhz = null);

internal sealed class CpuTelemetry(Func<TemperatureSample>? temperatureProbe = null)
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan MaximumLoadGap = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan TemperatureInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan TemperatureRetryDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan MaximumTemperatureGap = TimeSpan.FromSeconds(4);
    private const string TemperatureWaiting = "Температура: ожидание";
    private const string LoadWaiting = "Windows: ожидание";
    private static readonly CpuTelemetryStatus Empty = new(default, TemperatureWaiting, LoadWaiting);

    private RunState? active;

    public CpuReading Current => Status.Reading;

    internal bool HasSampledTemperature
    {
        get
        {
            RunState? run = Volatile.Read(ref active);
            return run is not null && !run.CancellationToken.IsCancellationRequested &&
                Volatile.Read(ref run.Temperature) is not null;
        }
    }

    public CpuTelemetryStatus Status
    {
        get
        {
            RunState? run = Volatile.Read(ref active);
            if (run is null || run.CancellationToken.IsCancellationRequested)
                return Empty;

            LoadSnapshot? load = Volatile.Read(ref run.Load);
            TemperatureSnapshot? temperature = Volatile.Read(ref run.Temperature);
            long now = Stopwatch.GetTimestamp();
            bool loadStale = load?.Value is not null && Stopwatch.GetElapsedTime(load.At, now) > MaximumLoadGap;
            bool temperatureStale = temperature is { Value: not null } or { FrequencyMhz: not null } &&
                Stopwatch.GetElapsedTime(temperature.At, now) > temperature.Lifetime;
            return new CpuTelemetryStatus(
                new CpuReading(temperatureStale ? null : temperature?.Value, loadStale ? null : load?.Value,
                    temperatureStale ? null : temperature?.FrequencyMhz),
                temperatureStale ? temperature!.StaleSource : temperature?.Source ?? TemperatureWaiting,
                loadStale ? "Windows: показание устарело" : load?.Source ?? LoadWaiting);
        }
    }

    public Task RunAsync(CancellationToken cancellationToken)
    {
        var run = new RunState(cancellationToken);
        if (Interlocked.CompareExchange(ref active, run, null) is not null)
            throw new InvalidOperationException("CPU telemetry is already running.");

        return RunSourcesAsync(run);
    }

    public static async Task WaitForStopAsync(Task sampling)
    {
        if (sampling.IsCompleted ||
            await Task.WhenAny(sampling, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false) == sampling)
        {
            await sampling.ConfigureAwait(false);
            return;
        }

        // A native driver call can outlive cancellation. Its worker is a background thread.
        _ = sampling.ContinueWith(static task => Trace.TraceError(task.Exception!.GetBaseException().GetType().Name),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task RunSourcesAsync(RunState run)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(run.CancellationToken);
        try
        {
            stop.Token.ThrowIfCancellationRequested();

            Task loadSource = Task.Run(() => SampleLoadAsync(run, stop.Token));
            // Opening a CPU sensor can block in the native driver for several seconds.
            Task temperatureSource = Task.Factory.StartNew(() => SampleTemperature(run, stop.Token),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            await Task.WhenAny(loadSource, temperatureSource).ConfigureAwait(false);
            await stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(loadSource, temperatureSource).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (run.CancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            Volatile.Write(ref active, null);
        }
    }

    private static async Task SampleLoadAsync(RunState run, CancellationToken token)
    {
        using var loadSource = new WindowsCpuLoad();
        using var timer = new PeriodicTimer(SampleInterval);
        long priorLoadAt = 0;
        do
        {
            long loadAt = Stopwatch.GetTimestamp();
            double? load = loadSource.Sample();
            if (priorLoadAt == 0 || Stopwatch.GetElapsedTime(priorLoadAt, loadAt) > MaximumLoadGap)
                load = null;
            priorLoadAt = loadAt;

            Volatile.Write(ref run.Load, new LoadSnapshot(load, loadAt,
                load is not null ? loadSource.Name : loadSource.Unavailable));
        }
        while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
    }

    private void SampleTemperature(RunState run, CancellationToken token)
    {
        using var fallback = new PawnIoTemperature();
        TemperatureSample Probe() => temperatureProbe is null ? ReadTemperature(fallback) : temperatureProbe();
        while (!token.IsCancellationRequested)
        {
            TemperatureSample temperature = Probe();
            // A hardware poll can skip a sensor. Retry once without extending
            // the previous sample's lifetime or publishing a transient gap.
            if (temperature.Celsius is null && run.Temperature is { Value: not null } previous &&
                Stopwatch.GetElapsedTime(previous.At) + TemperatureRetryDelay < previous.Lifetime)
            {
                if (token.WaitHandle.WaitOne(TemperatureRetryDelay)) break;
                temperature = Probe();
            }
            if (token.IsCancellationRequested)
                break;

            TimeSpan lifetime = temperature.ValidFor < MaximumTemperatureGap
                ? temperature.ValidFor
                : MaximumTemperatureGap;
            Volatile.Write(ref run.Temperature, new TemperatureSnapshot(temperature.Celsius, Stopwatch.GetTimestamp(),
                lifetime, temperature.Source, temperature.FrequencyMhz));

            if (token.WaitHandle.WaitOne(TemperatureInterval))
                break;
        }
    }

    private static TemperatureSample ReadTemperature(PawnIoTemperature fallback)
    {
        TemperatureSample hwInfo = HwInfoTemperature.Read();
        if (hwInfo.Celsius is not null)
        {
            fallback.Close();
            return hwInfo;
        }

        TemperatureSample alternative = fallback.Read();
        return alternative.Celsius is not null
            ? alternative
            : new TemperatureSample(null, hwInfo.Source + " · " + alternative.Source);
    }

    private sealed class RunState(CancellationToken cancellationToken)
    {
        public readonly CancellationToken CancellationToken = cancellationToken;
        public LoadSnapshot? Load;
        public TemperatureSnapshot? Temperature;
    }

    private sealed record LoadSnapshot(double? Value, long At, string Source);
    private sealed record TemperatureSnapshot(double? Value, long At, TimeSpan Lifetime, string Source, double? FrequencyMhz)
    {
        public string StaleSource { get; } = Source + ": показание устарело";
    }
}
