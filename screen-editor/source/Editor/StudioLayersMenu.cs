namespace JungleScreen;

// Most keys are multipliers. "waterLevel" and "waterActivity" override automatic inputs.
internal static class StudioLayersMenu
{
    internal sealed record Item(string Key, string Name)
    {
        public override string ToString() => Name;
    }

    internal sealed record Group(string Title, string Icon, string? Master, Item[] Items);

    internal static readonly Group[] Groups =
    [
        new("Вода", "Waves", "water",
        [
            new("waterLevel", "Уровень воды"), new("waterActivity", "Активность"),
            new("water", "Видимость воды"), new("waves", "Высота волн"),
            new("refraction", "Преломление"), new("caustics", "Блики на дне"),
            new("bubbles", "Пузырьки"), new("spray", "Брызги"), new("foam", "Пена"),
            new("waveDirect", "Прямая волна"), new("waveReflected", "Отражение"),
            new("waveCrossSea", "Поперечная"), new("waveChop", "Рябь")
        ]),
        new("Погода", "Cloud", "weatherEffects",
        [
            new("weatherEffects", "Интенсивность"), new("precipitation", "Осадки"),
            new("wind", "Ветер"), new("fog", "Туман"), new("wetness", "Влажность"),
            new("lightning", "Молнии"), new("daylight", "Дневной свет")
        ]),
        new("Явления", "Sparkles", null,
            [new("spark", "Искра"), new("beetle", "Жук"), new("dew", "Капля")]),
        new("Листья", "Leaf", "foliage",
        [
            new("foliage", "Все листья"), new("sway", "Качание"),
            ..Enumerable.Range(1, 12).Select(i => new Item($"leaf{i:00}", $"Лист {i}"))
        ]),
        new("Импульсы платы", "Board", "pulses",
            [new("pulses", "Все импульсы"), new("pulseCore", "Дорожки"), new("pulseHalo", "Ореол")]),
        new("Подсветка", "Sun", "lighting",
        [
            new("lighting", "Общий свет"), new("emission", "Свечение"), new("lamp", "Лампа"),
            new("shimmer", "Мерцание")
        ]),
        new("Накал", "Heat", "heat", [new("heat", "Сила нагрева")]),
        new("Иней", "Snowflake", "frost", [new("frost", "Слой инея")]),
        new("Основа", "Base", null, [new("background", "Яркость фона"), new("front", "Передний план")])
    ];

    internal static readonly Item[] Sources =
    [
        new("", "Вручную"), new("cpu.temp", "Температура CPU"),
        new("cpu.load", "Загрузка CPU"), new("cpu.freq", "Частота CPU")
    ];

    internal static readonly Item[] WaterSources = [new("auto", "Авто"), ..Sources];

    internal static readonly Item[] Effects =
    [
        new("auto", "Авто"), new("spark", "Искра"), new("beetle", "Жук"),
        new("dew", "Капля"), new("off", "Без явлений")
    ];

    internal static readonly Item[] Weather =
    [
        new("winter-night", "Зимняя ночь"), new("clear", "Ясно"), new("sunset", "Закат"),
        new("rain", "Дождь"), new("thunderstorm", "Гроза"), new("snow", "Снег"),
        new("dawn", "Рассвет"), new("fog", "Туман"), new("partly-cloudy", "Переменная облачность"),
        new("overcast", "Пасмурно"), new("drizzle", "Морось"), new("freezing-rain", "Ледяной дождь"),
        new("sleet", "Мокрый снег"), new("snowstorm", "Ночной снегопад"), new("hail", "Град"),
        new("night", "Ночь"), new("wet-dusk", "Влажные сумерки"), new("off", "Без погоды"),
        new("auto", "По координатам")
    ];

    internal static StudioBinding? DefaultBinding(string source) => source switch
    {
        "cpu.temp" => new(source, 40, 90),
        "cpu.load" => new(source, 0, 100),
        "cpu.freq" => new(source, 1, 6),
        _ => null
    };

    internal static string Unit(string source) => source switch
    {
        "cpu.temp" => "°C",
        "cpu.freq" => "ГГц",
        _ => "%"
    };

    internal static string Hint(string key) => key switch
    {
        "waterLevel" => "Уровень воды следует за температурой CPU.",
        "waterActivity" => "Движение воды зависит от загрузки CPU.",
        "water" => "Видимость всей воды. Высота регулируется в «Уровне воды».",
        "spray" or "foam" => "Брызги и пена заметнее при высокой загрузке CPU.",
        "waves" => "Уменьшает высоту всех волн и ряби. Пузырьки и преломление остаются.",
        "waveDirect" or "waveReflected" or "waveCrossSea" or "waveChop" =>
            "Множитель действует поверх общей настройки волн.",
        "weatherEffects" => "Сила погодных эффектов в сцене. На показания виджета не влияет.",
        "lightning" => "Вспышки видны во время грозы.",
        "precipitation" => "Управляет дождём, снегом и градом, если они есть в выбранной погоде.",
        "wetness" => "Меняет влажность, слякоть, снежный покров и гололёд.",
        "daylight" => "Ослабляет дневной свет. Ночью изменение может быть незаметно.",
        "fog" or "wind" => "Усиливает или ослабляет эффект в пределах выбранной погоды.",
        "spark" or "beetle" or "dew" => "Видимость явления, когда оно появляется в сцене.",
        "foliage" => "Управляет 12 подвижными листьями. На фоне остаётся статичная зелень.",
        "sway" => "Размах движения зависит от ветра.",
        "pulses" => "Дорожки на плате и их отражения в воде. Искра регулируется в «Явлениях».",
        "lighting" => "Подсветка платы и лампа. Дневной свет регулируется в «Погоде».",
        "heat" => "Свечение металла, нагрев воды и подсыхание листьев заметнее при 90 °C.",
        "frost" => "Иней и корка льда заметнее при 20 °C. Снег и гололёд зависят от погоды.",
        "front" => "Обод, кабель, побег и крупные листья. Подвижные листья регулируются отдельно.",
        "background" => "Ноль затемняет нижний слой до чёрного. Передний план остаётся.",
        _ => ""
    };
}
