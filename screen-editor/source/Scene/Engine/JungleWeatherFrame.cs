namespace SceneEngine.LiveScenes;

/// <summary>Weather inputs for one Jungle frame. The default preserves the original scene.</summary>
public readonly record struct JungleWeatherFrame
{
    public bool Enabled { get; init; }
    public float Daylight { get; init; }
    public float CloudCover { get; init; }
    public float Fog { get; init; }
    public float ThunderFlash { get; init; }
    public float Rain { get; init; }
    public float Snow { get; init; }
    public float Hail { get; init; }
    public float WindX { get; init; }
    public float WindZ { get; init; }
    public float WindStrength { get; init; }
    public float Wetness { get; init; }
    public float SnowCover { get; init; }
    public float Slush { get; init; }
    public float IceGlaze { get; init; }
    public float AirTemperature { get; init; }
    // 0 is sunrise, 1 is sunset. A missing solar timetable uses the neutral midpoint.
    public float? SolarProgress { get; init; }
    public float Twilight { get; init; }
}
