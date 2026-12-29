using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace JungleScreen.Scenes;

internal record RangeSpec(string Title, double Min, double Max, double Default, double Step);
internal record Signal(string Title, string Unit, double Min, double Max, double DefaultHigh);

internal static class Catalog
{
    internal const int Version = 1, Limit = 32;
    internal static readonly Dictionary<string, string> Shapes = new()
    {
        ["sphere"] = "Сфера", ["ring"] = "Кольцо", ["box"] = "Куб", ["cylinder"] = "Цилиндр"
    };
    internal static readonly Dictionary<string, Signal> Signals = new()
    {
        ["cpu.load"] = new("Загрузка CPU", "%", 0, 100, 100),
        ["ram.load"] = new("Занято ОЗУ", "%", 0, 100, 100),
        ["ram.free"] = new("Свободно ОЗУ", "ГиБ", 0, 1048576, 64),
        ["cpu.temp"] = new("Температура ЦП", "°C", 0, 130, 100),
        ["cpu.freq"] = new("Частота ЦП", "ГГц", 0, 12, 6),
        ["cpu.watts"] = new("Мощность ЦП", "Вт", 0, 2000, 150),
        ["gpu.load"] = new("Загрузка GPU", "%", 0, 100, 100),
        ["gpu.temp"] = new("Температура GPU", "°C", 0, 130, 100),
        ["gpu.fan"] = new("Вентилятор GPU", "об/мин", 0, 30000, 3000),
        ["gpu.watts"] = new("Мощность GPU", "Вт", 0, 3000, 450)
    };
    internal static readonly Dictionary<string, RangeSpec> Properties = new()
    {
        ["x"] = new("Позиция X", -4, 4, 0, .05),
        ["y"] = new("Позиция Y", -3, 3, 0, .05),
        ["z"] = new("Глубина Z", -4, 4, 0, .05),
        ["size"] = new("Размер", .1, 4, 1, .05),
        ["height"] = new("Высота ×", .05, 3, 1, .05),
        ["tilt"] = new("Наклон X, °", -180, 180, 0, 1),
        ["turn"] = new("Поворот Y, °", -180, 180, 0, 1),
        ["roll"] = new("Поворот Z, °", -180, 180, 0, 1),
        ["spin"] = new("Вращение, °/с", -180, 180, 0, 1),
        ["mass"] = new("Масса", .1, 10, 1, .1),
        ["drag"] = new("Парусность", 0, 2, 1, .05),
        ["bounce"] = new("Отскок", 0, 1, .45, .05),
        ["glow"] = new("Свечение", 0, 1, .12, .01)
    };
}

internal record Link(string Source, double Low, double High, double From, double To)
{
    internal double Map(double? value, double fallback) =>
        value is double v && double.IsFinite(v)
            ? From + (To - From) * Math.Clamp((v - Low) / (High - Low), 0, 1)
            : fallback;
}

internal record Part(string Id, string Shape, string Name, string Color)
{
    public string Body { get; init; } = "fixed";
    public string? Parent { get; init; }
    public Dictionary<string, Track> Tracks { get; init; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GeometryData? Geometry { get; init; }
    public Dictionary<string, double> Values { get; init; } = new();
    public Dictionary<string, Link> Links { get; init; } = new();

    internal double Base(string key) => Values.GetValueOrDefault(key, Catalog.Properties[key].Default);
    internal double Evaluate(string key, IReadOnlyDictionary<string, double?> sample)
    {
        double value = Base(key);
        return Links.TryGetValue(key, out var link) ? link.Map(sample.GetValueOrDefault(link.Source), value) : value;
    }
}

internal record Scene(int Version, List<Part> Objects)
{
    public World World { get; init; } = new();
    public double Camera { get; set; }
    internal Scene Snapshot() => new(Version, Objects.Select(p =>
        p with { Values = new(p.Values), Links = new(p.Links), Tracks = new(p.Tracks) }).ToList()) { Camera = Camera, World = World.Copy() };
    private const int MaxBytes = 8 * 1024 * 1024;
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false, MaxDepth = 12
    };

    internal static Scene Read(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > MaxBytes) throw new InvalidDataException("Сцена больше 8 МиБ.");
        using var reader = new StreamReader(file, new System.Text.UTF8Encoding(false, true));
        return Parse(reader.ReadToEnd());
    }

    internal static Scene Parse(string json)
    {
        var scene = JsonSerializer.Deserialize<Scene>(json, Json) ?? throw new InvalidDataException("Нет сцены.");
        scene.Validate();
        return scene;
    }

    internal void Validate()
    {
        World.Validate();
        if (!double.IsFinite(Camera) || Camera is < -180 or > 180)
            throw new InvalidDataException("Поворот камеры должен быть в пределах ±180°.");
        if (Version != Catalog.Version || Objects.Count > Catalog.Limit)
            throw new InvalidDataException("Нужна сцена версии 1, до 32 объектов.");
        var ids = new HashSet<string>();
        int vertices = 0, triangles = 0;
        foreach (var p in Objects)
        {
            if (p is null || !Regex.IsMatch(p.Id, @"\A[a-zA-Z0-9_-]{1,48}\z") || !ids.Add(p.Id))
                throw new InvalidDataException("Нет объекта, неверный или повторный id.");
            if (p.Body is not ("fixed" or "free" or "float")) throw new InvalidDataException("Неверная физика.");
            foreach (var (key, track) in p.Tracks)
            {
                if (track == null || !double.IsFinite(track.Seconds) || track.Seconds is < .2 or > 120 || p.Links.ContainsKey(key))
                    throw new InvalidDataException("Проверьте период или снимите связь с датчиком.");
                Check(key, track.To);
            }
            if (p.Geometry != null)
            {
                p.Geometry.Validate();
                vertices += p.Geometry.Positions.Length / 3;
                triangles += p.Geometry.Indices.Length / 3;
                GeometryData.CheckBudget(vertices, triangles);
            }
            if ((p.Geometry != null ? p.Shape != "mesh" : !Catalog.Shapes.ContainsKey(p.Shape)) || string.IsNullOrWhiteSpace(p.Name)
                || p.Name.Length > 40 || p.Name.Any(char.IsControl) || !Regex.IsMatch(p.Color, @"\A#[0-9a-fA-F]{6}\z"))
                throw new InvalidDataException($"Проверьте форму, имя и цвет объекта {p.Id}.");
            foreach (var (key, value) in p.Values)
                Check(key, value);
            foreach (var (key, link) in p.Links)
            {
                if (link is null || !Catalog.Signals.TryGetValue(link.Source, out var signal) ||
                    !double.IsFinite(link.Low) || !double.IsFinite(link.High) ||
                    link.Low < signal.Min || link.Low >= link.High || link.High > signal.Max)
                    throw new InvalidDataException($"Проверьте датчик и диапазон для {p.Id}.{key}.");
                Check(key, link.From);
                Check(key, link.To);
            }
            void Check(string key, double value)
            {
                if (!Catalog.Properties.TryGetValue(key, out var prop) || !double.IsFinite(value)
                    || value < prop.Min || value > prop.Max)
                    throw new InvalidDataException($"Неизвестное свойство или значение вне диапазона для {p.Id}.{key}.");
            }
        }
        Dynamics.Order(this);
    }

    internal void Save(string path, bool overwrite = true)
    {
        if (!path.EndsWith(".screenscene", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Сохраните файл с расширением .screenscene.");
        Validate();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(this, Json);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Сцена больше 8 МиБ.");
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, path, overwrite);
        }
        finally { File.Delete(tmp); }
    }
}
