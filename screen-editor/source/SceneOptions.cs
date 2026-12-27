namespace JungleScreen;

internal sealed record SceneOptions
{
    internal static readonly string[] WeatherPresets =
    [
        "off", "auto", "clear", "partly-cloudy", "overcast", "fog", "drizzle", "rain", "freezing-rain",
        "sleet", "snow", "snowstorm", "hail", "thunderstorm", "dawn", "sunset", "night", "winter-night", "wet-dusk"
    ];

    public bool LiveCpu { get; init; } = false;
    public int DemoTemperature { get; init; } = 52;
    public int DemoLoad { get; init; } = 32;
    public string Weather { get; init; } = "clear";
    internal SceneOptions WithoutLocation() => this with
    {
        Latitude = null, Longitude = null, Weather = Weather == "auto" ? "clear" : Weather
    };
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public string Effect { get; init; } = "auto";
    public int Direct { get; init; } = 3;
    public int Reflected { get; init; } = 2;
    public int CrossSea { get; init; }
    public int Chop { get; init; } = 1;
    public int Fps { get; init; } = 30;
    public int Rotation { get; init; }

    internal SceneOptions Normalize() => this with
    {
        DemoTemperature = Math.Clamp(DemoTemperature, 20, 100),
        DemoLoad = Math.Clamp(DemoLoad, 0, 100),
        Weather = WeatherPresets.Contains(Weather, StringComparer.Ordinal) ? Weather : "clear",
        Latitude = Latitude is >= -90 and <= 90 ? Latitude : null,
        Longitude = Longitude is >= -180 and <= 180 ? Longitude : null,
        Effect = Effect is "auto" or "off" or "spark" or "beetle" or "dew" ? Effect : "auto",
        Direct = Math.Clamp(Direct, 0, 3),
        Reflected = Math.Clamp(Reflected, 0, 3),
        CrossSea = Math.Clamp(CrossSea, 0, 3),
        Chop = Math.Clamp(Chop, 0, 3),
        Fps = Fps is 15 or 22 or 30 ? Fps : 30,
        Rotation = Rotation == 180 ? 180 : 0
    };
}

internal readonly record struct JungleReading(float? Celsius, float? FrequencyMhz, float? LoadPercent, string Source);
