using System.Diagnostics;
using System.Text.Json;
using SceneEngine.LiveScenes;

namespace JungleScreen;

internal sealed class JungleWeatherProvider : IDisposable
{
    private const double RefreshSeconds = 600;
    private const double RetrySeconds = 120;
    private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(90);
    private static readonly TimeSpan FutureTolerance = TimeSpan.FromMinutes(5);
    private readonly HttpClient client;
    private (double Latitude, double Longitude)? location;
    private JungleWeatherObservation? observation;
    private JungleWeatherState weatherState = new();
    private WeatherRequest? pending;
    private double nextAttempt;
    private bool requestFailed;

    internal JungleWeatherProvider() : this(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { }

    internal JungleWeatherProvider(HttpMessageHandler handler) =>
        client = new(handler) { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 512 * 1024 };

    internal (JungleWeatherFrame Frame, JungleWeatherReadout? Readout, string Status) Read(
        SceneOptions options, DateTimeOffset now, double seconds)
    {
        SetLocation(options.Weather == "auto" &&
            options.Latitude is double latitude && latitude is >= -90 and <= 90 &&
            options.Longitude is double longitude && longitude is >= -180 and <= 180
            ? (latitude, longitude) : null);
        if (options.Weather != "auto")
        {
            if (!JungleWeatherState.TryGetPreset(options.Weather, out var preset, out int? presetCode))
                return (default, null, "Погода выключена");
            return (JungleWeatherState.AnimatePreset(preset, seconds),
                PresetReadout(preset, presetCode), "Погода по сценарию");
        }

        if (location is not { } point)
            return NightFallback("Укажите координаты для погоды");

        if (pending is { Fetch.IsCompleted: true } completed)
        {
            var reading = completed.Fetch.GetAwaiter().GetResult();
            completed.Cancellation.Dispose();
            pending = null;
            bool usable = reading is not null && IsUsable(reading, now) &&
                (observation is null || reading.ObservedAt >= observation.ObservedAt);
            requestFailed = !usable;
            if (usable)
                observation = reading;
            nextAttempt = seconds + (usable ? RefreshSeconds : RetrySeconds);
        }
        if (pending is null && seconds >= nextAttempt)
        {
            var cancellation = new CancellationTokenSource();
            pending = new(cancellation, FetchAsync(point.Latitude, point.Longitude, cancellation.Token));
        }

        if (observation is not { } current || !IsUsable(current, now))
            return NightFallback(requestFailed ? "Open-Meteo · нет данных" : "Open-Meteo · загрузка");

        int first = 0;
        while (first < current.Forecast.Count && current.Forecast[first].Time <= now)
            first++;
        return (weatherState.Update(current, now, seconds),
            JungleWeatherReadout.FromCode(current.AirTemperature, current.WeatherCode) with
            {
                Observation = current,
                AgeMinutes = Math.Max(0, (int)(now - current.ObservedAt).TotalMinutes),
                UpdateFailed = requestFailed,
                IsNight = !current.IsDay,
                FirstHour = first
            },
            requestFailed ? "Open-Meteo · последнее наблюдение" : "Погода · Open-Meteo");
    }

    internal static JungleWeatherReadout PresetReadout(JungleWeatherFrame preset, int? code)
    {
        var reading = code is int n ? JungleWeatherReadout.FromCode(preset.AirTemperature, n)
            : new JungleWeatherReadout(preset.AirTemperature, "Мокрый снег");
        return reading with { IsNight = preset.Daylight == 0 };
    }

    private static (JungleWeatherFrame Frame, JungleWeatherReadout? Readout, string Status) NightFallback(string status)
    {
        JungleWeatherState.TryGetPreset("night", out var night);
        return (night, null, status);
    }

    private void SetLocation((double Latitude, double Longitude)? next)
    {
        if (location == next)
            return;
        CancelPending();
        location = next;
        observation = null;
        weatherState = new();
        nextAttempt = 0;
        requestFailed = false;
    }

    private async Task<JungleWeatherObservation?> FetchAsync(double latitude, double longitude, CancellationToken token)
    {
        try
        {
            return await JungleWeatherSource.FetchAsync(client, latitude, longitude, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or IOException or OperationCanceledException)
        {
            // Weather outages should leave the preview and panel running.
            Debug.WriteLine($"Open-Meteo: {error.GetType().Name}");
            return null;
        }
    }

    private static bool IsUsable(JungleWeatherObservation current, DateTimeOffset now) =>
        now - current.ObservedAt <= FreshFor && current.ObservedAt - now <= FutureTolerance;

    private void CancelPending()
    {
        if (pending is not { } request)
            return;
        pending = null;
        request.Cancellation.Cancel();
        _ = ReleaseAsync(request);
    }

    private static async Task ReleaseAsync(WeatherRequest request)
    {
        try { await request.Fetch.ConfigureAwait(false); }
        catch (Exception error) { Debug.WriteLine(error.GetType().Name); }
        finally { request.Cancellation.Dispose(); }
    }

    public void Dispose()
    {
        CancelPending();
        client.Dispose();
    }

    private sealed record WeatherRequest(CancellationTokenSource Cancellation, Task<JungleWeatherObservation?> Fetch);
}
