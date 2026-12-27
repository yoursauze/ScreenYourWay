namespace JungleScreen;

internal readonly record struct JungleWeatherReadout(float Celsius, string? Condition)
{
    // Both scene presets and hover previews have no remote observation.
    internal JungleWeatherObservation? Observation { get; init; }
    internal int? Code { get; init; }
    internal bool IsNight { get; init; }
    internal bool UpdateFailed { get; init; }
    internal int AgeMinutes { get; init; }
    internal int FirstHour { get; init; }

    internal static JungleWeatherReadout FromCode(float celsius, int code) => new(celsius, code switch
    {
        0 => "Ясно",
        1 => "Малооблачно",
        2 => "Облачно",
        3 => "Пасмурно",
        45 or 48 => "Туман",
        51 or 53 or 55 => "Морось",
        56 or 57 => "Ледяная морось",
        61 or 63 => "Дождь",
        65 or 80 or 81 or 82 => "Ливень",
        66 or 67 => "Ледяной дождь",
        71 or 73 or 77 or 85 => "Снег",
        75 or 86 => "Снегопад",
        95 or 97 => "Гроза",
        96 or 99 => "Гроза с градом",
        _ => null
    }) { Code = code };
}
