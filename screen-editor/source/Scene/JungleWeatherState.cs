using System.Runtime.CompilerServices;
using SceneEngine.LiveScenes;

namespace JungleScreen;

internal sealed class JungleWeatherState
{
    private static readonly TimeSpan MaximumObservationAge = TimeSpan.FromMinutes(90);
    private static readonly TimeSpan FutureTolerance = TimeSpan.FromMinutes(5);
    private static readonly ConditionalWeakTable<JungleWeatherObservation, PreparedWeather> PreparedObservations = new();
    private JungleWeatherObservation? latest;
    private DateTimeOffset? sunrise, sunset;
    private WeatherTarget observedTarget;
    private JungleWeatherFrame current;
    private double clock;
    private float gustPeak;
    private float thunderPotential;

    // Weather observations are immutable. The new panel can inherit accumulated conditions
    // while leaving the CPU panel in control of its existing render clock.
    internal JungleWeatherState Copy() => (JungleWeatherState)MemberwiseClone();

    internal JungleWeatherFrame Update(JungleWeatherObservation? observation, DateTimeOffset now, double renderSeconds)
    {
        if (observation is { } observed && !ReferenceEquals(observed, latest) &&
            now - observed.ObservedAt <= MaximumObservationAge &&
            observed.ObservedAt - now <= FutureTolerance &&
            (latest is null || observed.ObservedAt >= latest.ObservedAt))
        {
            (sunrise, sunset) = (observed.Sunrise, observed.Sunset);
            observedTarget = Prepare(observed);
            latest = observed;
        }

        if (latest is not { } snapshot)
            return default;

        double previous = clock;
        if (double.IsFinite(renderSeconds))
            clock = Math.Max(clock, renderSeconds);
        float elapsed = (float)Math.Min(clock - previous, 300);
        var (daylight, solarProgress, twilight) = SolarAt(sunrise, sunset, snapshot.IsDay, now, snapshot.LocalOffset);
        bool fresh = now - snapshot.ObservedAt <= MaximumObservationAge;
        WeatherTarget target = fresh
            ? observedTarget
            : new(new() { Enabled = true, AirTemperature = snapshot.AirTemperature },
                  GustPeak: 0, Thunder: 0, ExistingCover: 0);

        JungleWeatherFrame frame = target.Frame with { Daylight = daylight, SolarProgress = solarProgress, Twilight = twilight };
        if (!current.Enabled)
        {
            current = frame with { SnowCover = Math.Max(target.ExistingCover, frame.SnowCover * 0.22f) };
            gustPeak = target.GustPeak;
            thunderPotential = target.Thunder;
        }
        else
        {
            float light = BlendFactor(elapsed, 12);
            float particles = BlendFactor(elapsed, 8);
            float wind = BlendFactor(elapsed, 12);
            float meltwater = fresh ? 0.65f * current.SnowCover * SmoothStep(frame.AirTemperature, -0.5f, 4) : 0;
            float desiredWetness = Math.Max(frame.Wetness, meltwater);
            float wet = BlendFactor(elapsed, desiredWetness > current.Wetness ? 65 : 480 + 300 * (1 - daylight));
            float snow = BlendFactor(elapsed, frame.SnowCover > current.SnowCover ? 160 :
                Lerp(1800, 360, SmoothStep(frame.AirTemperature, -1, 6)));
            float wetness = Lerp(current.Wetness, desiredWetness, wet);
            float snowCover = Lerp(current.SnowCover, frame.SnowCover, snow);
            float slush = Slush(frame.AirTemperature, wetness, snowCover, frame.Snow);
            current = frame with
            {
                Daylight = Lerp(current.Daylight, frame.Daylight, light),
                CloudCover = Lerp(current.CloudCover, frame.CloudCover, light),
                Fog = Lerp(current.Fog, frame.Fog, light),
                Rain = Lerp(current.Rain, frame.Rain, particles),
                Snow = Lerp(current.Snow, frame.Snow, particles),
                Hail = Lerp(current.Hail, frame.Hail, particles),
                WindX = Lerp(current.WindX, frame.WindX, wind),
                WindZ = Lerp(current.WindZ, frame.WindZ, wind),
                WindStrength = Lerp(current.WindStrength, frame.WindStrength, wind),
                Wetness = wetness,
                SnowCover = snowCover,
                Slush = Lerp(current.Slush, slush, wet),
                IceGlaze = Lerp(current.IceGlaze, frame.IceGlaze,
                    BlendFactor(elapsed, frame.IceGlaze > current.IceGlaze ? 90 : Lerp(820, 240,
                        SmoothStep(frame.AirTemperature, -1, 6))))
            };
            gustPeak = Lerp(gustPeak, target.GustPeak, wind);
            thunderPotential = Lerp(thunderPotential, target.Thunder, particles);
        }

        float gust = GustAt(clock);
        return current with
        {
            WindStrength = Lerp(current.WindStrength, Math.Max(current.WindStrength, gustPeak), gust),
            ThunderFlash = thunderPotential > 0.005f ? thunderPotential * ThunderAt(clock) : 0
        };
    }

    private static WeatherTarget Prepare(JungleWeatherObservation observation)
    {
        if (PreparedObservations.TryGetValue(observation, out var prepared))
            return prepared.Target;

        // The render worker and Cougar output can see a new observation at the same time.
        lock (PreparedObservations)
            return PreparedObservations.GetValue(observation, static value => new(ForObservation(value))).Target;
    }

    internal static (float Nominal, float Gust, float Flash) ProbeMotion(
        JungleWeatherObservation observation, double gustSeconds, double flashSeconds)
    {
        WeatherTarget target = Prepare(observation);
        float nominal = target.Frame.WindStrength;
        return (nominal, Lerp(nominal, Math.Max(nominal, target.GustPeak), GustAt(gustSeconds)),
            target.Thunder > 0.005f ? target.Thunder * ThunderAt(flashSeconds) : 0);
    }

    private static WeatherTarget ForObservation(JungleWeatherObservation observation)
    {
        int code = observation.WeatherCode;
        var (expectedRain, expectedSnow, hail, thunder) = code switch
        {
            51 or 56 => (0.12f, 0f, 0f, 0f),
            53 => (0.21f, 0f, 0f, 0f),
            55 or 57 => (0.34f, 0f, 0f, 0f),
            61 or 66 or 80 => (0.26f, 0f, 0f, 0f),
            63 or 67 or 81 => (0.54f, 0f, 0f, 0f),
            65 => (0.83f, 0f, 0f, 0f),
            82 => (0.93f, 0f, 0f, 0f),
            71 or 85 => (0f, 0.27f, 0f, 0f),
            73 => (0f, 0.53f, 0f, 0f),
            75 => (0f, 0.86f, 0f, 0f),
            77 => (0f, 0.19f, 0f, 0f),
            86 => (0f, 0.92f, 0f, 0f),
            95 => (0.63f, 0f, 0f, 0.74f),
            96 => (0.63f, 0f, 0.43f, 0.74f),
            97 => (0.9f, 0f, 0f, 1f),
            99 => (0.9f, 0f, 0.83f, 1f),
            _ => (0f, 0f, 0f, 0f)
        };
        // The source standardizes cumulative precipitation to a 15-minute equivalent.
        float rain = Intensity(observation.RainMm, 1.8f, expectedRain);
        float snow = Intensity(observation.SnowCm, 0.65f, expectedSnow);
        float temperature = observation.AirTemperature;
        float clouds = Math.Max(Clamp01(observation.CloudCover), code switch
        {
            1 => 0.16f,
            2 => 0.44f,
            3 => 0.88f,
            45 or 48 => 0.64f,
            _ => 0.7f * Math.Max(rain, Math.Max(snow, thunder))
        });
        float fog = observation.VisibilityMeters is { } meters
            ? 1 - SmoothStep(meters, 180, 6200)
            : code is 45 or 48 ? 0.69f : 0;
        if (code is 45 or 48)
            fog = Math.Max(fog, 0.42f);

        float cold = 1 - SmoothStep(temperature, -0.5f, 5);
        float depth = Math.Max(0, observation.SnowDepthMeters);
        float reportedCover = depth / (depth + 0.075f) * Lerp(0.18f, 1, cold);
        float airborneCover = snow * 0.83f * cold;
        float rime = code == 48 ? 0.2f * cold : 0;
        float cover = Math.Max(reportedCover, Math.Max(airborneCover, rime));
        float melting = SmoothStep(temperature, -2, 3);
        float wetness = Clamp01(Math.Max(0.16f * fog, 1.45f * rain + 0.56f * hail + melting * (0.73f * snow + 0.46f * cover)));
        if (code is 56 or 57 or 66 or 67)
            wetness = Math.Max(wetness, 0.24f + 0.60f * rain);
        float wind = 0.76f * SmoothStep(observation.WindSpeed, 0.5f, 19);
        float gust = Lerp(wind, 1, SmoothStep(observation.WindGust - observation.WindSpeed, 0, 13));
        // Meteorological bearings point to the origin of the wind, opposite to travel.
        float bearing = observation.WindDirection * MathF.PI / 180;
        float windX = -MathF.Sin(bearing);
        var frame = new JungleWeatherFrame
        {
            Enabled = true,
            CloudCover = clouds,
            Fog = fog,
            Rain = rain,
            Snow = snow,
            Hail = hail,
            WindX = windX,
            WindZ = MathF.Cos(bearing),
            WindStrength = wind,
            Wetness = wetness,
            SnowCover = cover,
            Slush = Slush(temperature, wetness, Math.Max(reportedCover, airborneCover * 0.22f), snow),
            IceGlaze = code is 56 or 57 or 66 or 67 ? Clamp01(0.18f + 1.16f * rain) : 0,
            AirTemperature = temperature
        };
        return new(frame, gust, thunder, Math.Max(reportedCover, rime));
    }

    internal static (float Daylight, float? Progress, float Twilight) SolarAt(
        JungleWeatherObservation snapshot, DateTimeOffset now) =>
        SolarAt(snapshot.Sunrise, snapshot.Sunset, snapshot.IsDay, now, snapshot.LocalOffset);

    private static (float Daylight, float? Progress, float Twilight) SolarAt(
        DateTimeOffset? sunriseTime, DateTimeOffset? sunsetTime, bool isDay, DateTimeOffset now, TimeSpan localOffset)
    {
        if (sunriseTime is not { } sunrise || sunsetTime is not { } sunset || sunrise >= sunset)
            return (isDay ? 1 : 0, null, 0);

        // Reuse the previous day's solar times after local midnight until the next observation arrives.
        DateTime date = now.ToOffset(localOffset).Date;
        sunrise = OnDate(sunrise);
        sunset = OnDate(sunset);
        if (sunrise >= sunset)
            return (isDay ? 1 : 0, null, 0);
        float dawn = SmoothStep((float)(now - sunrise).TotalMinutes, -35, 45);
        float dusk = 1 - SmoothStep((float)(now - sunset).TotalMinutes, -45, 35);
        float progress = Clamp01((float)((now - sunrise).TotalSeconds / (sunset - sunrise).TotalSeconds));
        float daylight = Math.Min(dawn, dusk);
        float twilight = daylight is > 0 and < 1 ? dawn < dusk ? -1 : 1 : 0;
        return (daylight, progress, twilight);

        DateTimeOffset OnDate(DateTimeOffset solarTime)
        {
            DateTimeOffset local = solarTime.ToOffset(localOffset);
            return local.AddDays((date - local.Date).Days);
        }
    }

    private static float Slush(float temperature, float wet, float snowCover, float snow)
    {
        float nearFreezing = SmoothStep(temperature, -3, 0) * (1 - SmoothStep(temperature, 1.5f, 6));
        return nearFreezing * Clamp01(wet * (0.35f + 1.5f * snowCover + 0.65f * snow));
    }

    private static float Intensity(float amount, float typicalHeavyAmount, float fallback) =>
        amount > 0.001f ? MathF.Sqrt(Clamp01(amount / typicalHeavyAmount)) : fallback;

    private static float GustAt(double seconds)
    {
        float surge = (float)(0.5 - 0.5 * Math.Cos(seconds * (2 * Math.PI / 11.3)));
        float wobble = (float)(0.84 + 0.16 * Math.Cos(seconds * (2 * Math.PI / 3.7)));
        return SmoothStep(surge, 0.37f, 0.99f) * wobble;
    }

    private static float ThunderAt(double seconds)
    {
        double cycle = Math.Floor(seconds / 17);
        double offset = 3 + 8 * (0.5 + 0.5 * Math.Sin(cycle * 11.97));
        float age = (float)(seconds - cycle * 17 - offset);
        float first = SmoothStep(age, 0, 0.07f) * (1 - SmoothStep(age, 0.09f, 0.52f));
        float second = SmoothStep(age, 0.56f, 0.63f) * (1 - SmoothStep(age, 0.65f, 0.99f));
        return Math.Max(first, 0.47f * second);
    }

    private static float Clamp01(float value) => Math.Clamp(value, 0, 1);
    private static float Lerp(float from, float to, float amount) => from + (to - from) * amount;
    private static float BlendFactor(float elapsed, float seconds) => 1 - MathF.Exp(-elapsed / seconds);

    private static float SmoothStep(float value, float start, float end)
    {
        float t = Clamp01((value - start) / (end - start));
        return t * t * (3 - 2 * t);
    }

    internal static bool TryGetPreset(string name, out JungleWeatherFrame frame) => TryGetPreset(name, out frame, out _);

    internal static JungleWeatherFrame AnimatePreset(JungleWeatherFrame frame, double seconds) =>
        frame.ThunderFlash > 0 ? frame with { ThunderFlash = frame.ThunderFlash * ThunderAt(seconds) } : frame;

    internal static bool TryGetPreset(string name, out JungleWeatherFrame frame, out int? weatherCode)
    {
        var clear = new JungleWeatherFrame { Enabled = true, Daylight = 1, AirTemperature = 18, WindStrength = 0.1f,
            WindX = 0.38f, WindZ = 0.92f, SolarProgress = 0.5f };
        var overcast = clear with { CloudCover = 0.95f, AirTemperature = 11, WindStrength = 0.035f };
        var rain = overcast with { Rain = 0.65f, Wetness = 0.87f, WindStrength = 0.38f };
        var wetDusk = overcast with { Daylight = 0.27f, SolarProgress = 1, Twilight = 1,
            AirTemperature = 0.6f, Rain = 0.25f, Snow = 0.12f,
            Wetness = 0.81f, SnowCover = 0.14f, Slush = 0.58f, WindStrength = 0.13f };
        var snow = overcast with { Snow = 0.55f, AirTemperature = -6, SnowCover = 0.48f, WindStrength = 0.31f };
        var thunder = rain with { Daylight = 0.66f, Rain = 0.9f, WindStrength = 0.64f,
            WindX = 0.8f, WindZ = 0.6f, ThunderFlash = 0.55f };

        (JungleWeatherFrame Frame, int? Code) preset = name.ToLowerInvariant() switch
        {
            "clear" or "sunny" => (clear, 0),
            "partly-cloudy" => (clear with { CloudCover = 0.5f }, 2),
            "overcast" => (overcast, 3),
            "fog" => (overcast with { Fog = 0.72f, Wetness = 0.18f, WindStrength = 0.06f }, 45),
            "drizzle" => (overcast with { Rain = 0.19f, Wetness = 0.61f, WindStrength = 0.08f }, 51),
            "rain" => (rain, 63),
            "freezing-rain" => (wetDusk with { Daylight = 0.62f, SolarProgress = 0.5f, Twilight = 0,
                Rain = 0.56f, Snow = 0, AirTemperature = -2.3f,
                Slush = 0.28f, IceGlaze = 0.74f }, 67),
            "sleet" => (wetDusk with { Daylight = 0.62f, SolarProgress = 0.5f, Twilight = 0,
                Rain = 0.4f, Snow = 0.38f, WindStrength = 0.29f }, null),
            "snow" => (snow, 73),
            "snowstorm" or "night-snow" => (snow with { Daylight = 0, Snow = 0.92f, SnowCover = 0.73f,
                AirTemperature = -8, WindX = 0.86f, WindZ = 0.51f, WindStrength = 0.82f }, 86),
            "hail" => (thunder with { Rain = 0.46f, Hail = 0.77f }, 99),
            "thunderstorm" => (thunder, 95),
            "dawn" => (clear with { Daylight = 0.36f, SolarProgress = 0, Twilight = -1, CloudCover = 0.29f }, 1),
            "sunset" => (clear with { Daylight = 0.54f, SolarProgress = 1, Twilight = 1, CloudCover = 0.13f }, 1),
            "night" => (clear with { Daylight = 0, AirTemperature = 10, WindStrength = 0.06f }, 0),
            "winter-night" => (overcast with { Daylight = 0, CloudCover = 0.94f, AirTemperature = -9.3f,
                SolarProgress = 1, SnowCover = 0.694f, WindX = -0.629f, WindZ = 0.777f, WindStrength = 0.18f }, 3),
            "wet-dusk" => (wetDusk, null),
            _ => default
        };
        (frame, weatherCode) = preset;
        return frame.Enabled;
    }

    private sealed record PreparedWeather(WeatherTarget Target);
    private readonly record struct WeatherTarget(JungleWeatherFrame Frame, float GustPeak, float Thunder, float ExistingCover);
}
