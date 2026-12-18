using System.Text.Json;

namespace JungleScreen;

internal readonly record struct WeatherHour(DateTimeOffset Time, float Celsius, int? Code, bool? IsDay);

internal sealed record JungleWeatherObservation(
    DateTimeOffset ObservedAt,
    DateTimeOffset? Sunrise,
    DateTimeOffset? Sunset,
    float AirTemperature,
    int WeatherCode,
    float CloudCover,
    bool IsDay,
    float RainMm,
    float SnowCm,
    float SnowDepthMeters,
    float WindSpeed,
    float WindDirection,
    float WindGust,
    float? VisibilityMeters,
    TimeSpan LocalOffset)
{
    internal float? Humidity { get; init; }
    internal IReadOnlyList<WeatherHour> Forecast { get; init; } = Array.Empty<WeatherHour>();
}

internal static class JungleWeatherSource
{
    private const string ForecastFields =
        "&current=temperature_2m,weather_code,cloud_cover,is_day,rain,showers,snowfall,snow_depth," +
        "wind_speed_10m,wind_direction_10m,wind_gusts_10m,visibility,relative_humidity_2m" +
        "&hourly=temperature_2m,weather_code,is_day&forecast_hours=8" +
        "&daily=sunrise,sunset&forecast_days=1&timezone=auto&timeformat=unixtime" +
        "&temperature_unit=celsius&precipitation_unit=mm&wind_speed_unit=ms";

    internal static async Task<JungleWeatherObservation> FetchAsync(
        HttpClient client, double latitude, double longitude, CancellationToken cancellationToken)
    {
        string url = FormattableString.Invariant($"https://api.open-meteo.com/v1/forecast?latitude={latitude}&longitude={longitude}") +
            ForecastFields;
        using var response = await client.GetAsync(url, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return Parse(document.RootElement);
    }

    internal static JungleWeatherObservation Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("current", out var current) || current.ValueKind != JsonValueKind.Object)
            throw new JsonException("Open-Meteo response lacks the current weather object.");

        if (!current.TryGetProperty("time", out var time) || ReadUnixTime(time) is not { } observedAt)
            throw InvalidCurrentField("time");

        int isDay = RequiredInteger(current, "is_day", 0, 1);
        var (sunrise, sunset) = ReadSolarTimes(root, observedAt);
        float precipitationScale = 900f / (ReadNumber(current, "interval", 1) ?? 900f);
        var offset = ReadLocalOffset(root);
        return new JungleWeatherObservation(
            ObservedAt: observedAt,
            Sunrise: sunrise,
            Sunset: sunset,
            AirTemperature: RequiredNumber(current, "temperature_2m", -100, 70),
            WeatherCode: RequiredInteger(current, "weather_code", 0, 99),
            CloudCover: RequiredNumber(current, "cloud_cover", 0, 100) / 100f,
            IsDay: isDay == 1,
            RainMm: precipitationScale * ((ReadNumber(current, "rain", 0) ?? 0) + (ReadNumber(current, "showers", 0) ?? 0)),
            SnowCm: precipitationScale * (ReadNumber(current, "snowfall", 0) ?? 0),
            SnowDepthMeters: ReadNumber(current, "snow_depth", 0) ?? 0,
            WindSpeed: RequiredNumber(current, "wind_speed_10m", 0),
            WindDirection: RequiredNumber(current, "wind_direction_10m", 0, 360),
            WindGust: RequiredNumber(current, "wind_gusts_10m", 0),
            VisibilityMeters: ReadNumber(current, "visibility", 0),
            LocalOffset: offset ?? TimeSpan.Zero)
        {
            Humidity = ReadNumber(current, "relative_humidity_2m", 0, 100),
            Forecast = offset.HasValue ? ReadForecast(root, observedAt) : Array.Empty<WeatherHour>()
        };
    }

    private static IReadOnlyList<WeatherHour> ReadForecast(JsonElement root, DateTimeOffset observedAt)
    {
        if (!root.TryGetProperty("hourly", out var hours) || hours.ValueKind != JsonValueKind.Object ||
            !hours.TryGetProperty("time", out var times) || times.ValueKind != JsonValueKind.Array)
            return Array.Empty<WeatherHour>();

        var result = new List<WeatherHour>(8);
        var previous = observedAt;
        for (int i = 0; i < Math.Min(times.GetArrayLength(), 24); i++)
        {
            var field = At("temperature_2m", i);
            if (ReadUnixTime(times[i]) is not { } at || at <= previous ||
                at - observedAt > TimeSpan.FromHours(8) ||
                field.ValueKind != JsonValueKind.Number || !field.TryGetSingle(out var temperature) ||
                temperature is not (>= -100 and <= 70)) continue;
            var code = At("weather_code", i);
            var day = At("is_day", i);
            result.Add(new(at, temperature,
                code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out int n) && n is >= 0 and <= 99 ? n : null,
                day.ValueKind == JsonValueKind.Number && day.TryGetInt32(out int d) && d is 0 or 1 ? d == 1 : null));
            previous = at;
        }
        return result.AsReadOnly();

        JsonElement At(string name, int index) =>
            hours.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array &&
            index < array.GetArrayLength() ? array[index] : default;
    }

    private static TimeSpan? ReadLocalOffset(JsonElement root) =>
        root.TryGetProperty("utc_offset_seconds", out var offset) && offset.ValueKind == JsonValueKind.Number &&
        offset.TryGetInt32(out int seconds) &&
        seconds is >= -50_400 and <= 50_400 && seconds % 60 == 0
            ? TimeSpan.FromMinutes(seconds / 60)
            : null;

    private static (DateTimeOffset? Sunrise, DateTimeOffset? Sunset) ReadSolarTimes(
        JsonElement root, DateTimeOffset observedAt)
    {
        if (!root.TryGetProperty("daily", out var daily) || daily.ValueKind != JsonValueKind.Object ||
            !daily.TryGetProperty("time", out var days) || days.ValueKind != JsonValueKind.Array)
            return (null, null);

        // The API returns each requested local midnight as an absolute Unix timestamp.
        for (int index = 0; index < days.GetArrayLength(); index++)
        {
            if (ReadUnixTime(days[index]) is not { } midnight)
                continue;

            var timeSinceMidnight = observedAt - midnight;
            if (timeSinceMidnight >= TimeSpan.Zero && timeSinceMidnight < TimeSpan.FromHours(25) &&
                ReadDailyTime(daily, "sunrise", index) is { } rise &&
                ReadDailyTime(daily, "sunset", index) is { } set &&
                rise >= midnight && rise < set && set - midnight <= TimeSpan.FromHours(25))
                return (rise, set);
        }

        return (null, null);
    }

    private static DateTimeOffset? ReadDailyTime(JsonElement daily, string name, int index) =>
        daily.TryGetProperty(name, out var times) && times.ValueKind == JsonValueKind.Array &&
        index < times.GetArrayLength() ? ReadUnixTime(times[index]) : null;

    private static DateTimeOffset? ReadUnixTime(JsonElement field)
    {
        if (field.ValueKind != JsonValueKind.Number || !field.TryGetInt64(out long seconds) ||
            seconds < DateTimeOffset.MinValue.ToUnixTimeSeconds() ||
            seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            return null;

        return DateTimeOffset.FromUnixTimeSeconds(seconds);
    }

    private static int RequiredInteger(JsonElement current, string name, int min, int max)
    {
        if (!current.TryGetProperty(name, out var field) || field.ValueKind != JsonValueKind.Number ||
            !field.TryGetInt32(out int number) || number < min || number > max)
            throw InvalidCurrentField(name);

        return number;
    }

    private static float RequiredNumber(
        JsonElement current, string name, float min = float.MinValue, float max = float.MaxValue) =>
        ReadNumber(current, name, min, max) ?? throw InvalidCurrentField(name);

    private static float? ReadNumber(
        JsonElement current, string name, float min, float max = float.MaxValue)
    {
        if (!current.TryGetProperty(name, out var field) || field.ValueKind != JsonValueKind.Number ||
            !field.TryGetSingle(out float number) || !float.IsFinite(number) || number < min || number > max)
            return null;

        return number;
    }

    private static JsonException InvalidCurrentField(string name) =>
        new($"Open-Meteo current weather field '{name}' is missing or invalid.");
}
