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
        ["width"] = new("Ширина ×", .1, 3, 1, .05),
        ["depth"] = new("Глубина ×", .1, 3, 1, .05),
        ["red"] = new("Красный ×", 0, 2, 1, .01),
        ["green"] = new("Зелёный ×", 0, 2, 1, .01),
        ["blue"] = new("Синий ×", 0, 2, 1, .01),
        ["metal"] = new("Металл", 0, 1, 0, .01),
        ["rough"] = new("Шероховатость", .04, 1, .45, .01),
        ["tiling"] = new("Масштаб UV", .1, 12, 1, .05),
        ["u"] = new("Сдвиг U", -4, 4, 0, .01),
        ["v"] = new("Сдвиг V", -4, 4, 0, .01),
        ["mix"] = new("Текстура", 0, 1, 1, .01),
        ["speed"] = new("Темп клипа", 0, 4, 1, .05),
        ["friction"] = new("Трение", 0, 1, .35, .01),
        ["mass"] = new("Масса", .1, 10, 1, .1),
        ["drag"] = new("Парусность", 0, 2, 1, .05),
        ["bounce"] = new("Отскок", 0, 1, .45, .05),
        ["glow"] = new("Свечение", 0, 1, .12, .01)
    };
}

internal record Link(string Source, double Low, double High, double From, double To)
{
    internal double? Map(double? value) =>
        value is double v && double.IsFinite(v)
            ? From + (To - From) * Math.Clamp((v - Low) / (High - Low), 0, 1)
            : null;

    internal double Map(double? value, double fallback) => Map(value) ?? fallback;
}

internal record Part(string Id, string Shape, string Name, string Color)
{
    public int Clip { get; init; }
    public byte[]? Texture { get; init; }
    public string Body { get; init; } = "fixed";
    public string? Parent { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FollowRotation { get; init; }
    public Dictionary<string, Track> Tracks { get; init; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GeometryData? Geometry { get; init; }
    public Dictionary<string, double> Values { get; init; } = new();
    public Dictionary<string, Link> Links { get; init; } = new();

    internal double Base(string key)
    {
        if (Values.TryGetValue(key,out var value)) return value;
        if (key is "rough" or "metal" && Geometry?.Asset is { } asset)
            return key == "rough" ? Math.Max(.04,asset.Surfaces[0].Rough) : asset.Surfaces[0].Metal;
        return Catalog.Properties[key].Default;
    }
    internal double? Linked(string key, IReadOnlyDictionary<string, double?> sample) =>
        Links.TryGetValue(key, out var link) ? link.Map(sample.GetValueOrDefault(link.Source)) : null;
    internal double Evaluate(string key, IReadOnlyDictionary<string, double?> sample) => Linked(key,sample) ?? Base(key);
}

internal record Scene(int Version, List<Part> Objects)
{
    public bool ShowWidgets { get; set; } = true;
    public string Landscape { get; set; } = "none";
    public PatchNode[] Nodes { get; set; } = [];
    public World World { get; init; } = new();
    public double Camera { get; set; }
    internal Scene Snapshot() => new(Version, Objects.Select(p =>
        p with { Values = new(p.Values), Links = new(p.Links), Tracks = new(p.Tracks) }).ToList()) { Camera = Camera, World = World.Copy(), Nodes = Nodes.ToArray(), ShowWidgets = ShowWidgets, Landscape=Landscape };
    private const int MaxBytes = 64 * 1024 * 1024;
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
        if (file.Length > MaxBytes) throw new InvalidDataException("Сцена больше 64 МиБ.");
        using var reader = new StreamReader(file, new System.Text.UTF8Encoding(false, true));
        return Parse(reader.ReadToEnd());
    }

    internal static Scene Parse(string json)
    {
        // Per-document counters stop repeated compressed meshes before the whole scene is expanded.
        var options = new JsonSerializerOptions(Json);
        options.Converters.Insert(0,new GeometryConverter(canRead:true));
        var scene = JsonSerializer.Deserialize<Scene>(json, options) ?? throw new InvalidDataException("Нет сцены.");
        scene.Validate();
        return scene;
    }

    internal void Validate()
    {
        World.Validate();
        if (!double.IsFinite(Camera) || Camera is < -180 or > 180)
            throw new InvalidDataException("Поворот камеры должен быть в пределах ±180°.");
        if (!Scenery.Kinds.ContainsKey(Landscape)) throw new InvalidDataException("Нет такого окружения.");
        if (Version != Catalog.Version || Objects.Count > Catalog.Limit)
            throw new InvalidDataException("Нужна сцена версии 1, до 32 объектов.");
        var ids = new HashSet<string>();
        int vertices = 0, triangles = 0, pixels = 0, bytes = 0;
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
            if (p.Clip < 0 || p.Clip >= Math.Max(1, p.Geometry?.Asset?.Clips.Length ?? 0))
                throw new InvalidDataException("Нет выбранного клипа.");
            if (p.Texture != null)
            {
                pixels += Picture.Pixels(p.Texture);
                bytes += p.Texture.Length;
            }
            if (p.Geometry?.Asset is { } asset)
            {
                pixels += asset.Pixels;
                bytes += asset.Bytes.Length;
            }
            if (pixels > 16777216 || bytes > 32*1024*1024)
                throw new InvalidDataException("Лимит сцены — 16 Мп текстур и 32 МиБ ресурсов.");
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
        _ = new Patch(this);
    }

    internal void Save(string path, bool overwrite = true)
    {
        if (!path.EndsWith(".screenscene", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Сохраните файл с расширением .screenscene.");
        Validate();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(this, Json);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Сцена больше 64 МиБ.");
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, path, overwrite);
        }
        finally { File.Delete(tmp); }
    }
}
