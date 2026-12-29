using System.IO;
using System.Windows.Media.Media3D;

namespace JungleScreen.Scenes;

internal record Track(double To, double Seconds)
{
    internal double At(double from, double t) => from + (To - from) * (.5 - .5 * Math.Cos(Math.Tau * t / Seconds));
}

internal record World
{
    internal static readonly Dictionary<string, RangeSpec> Ranges = new()
    {
        ["lightX"] = new("Свет X", -8, 8, -3, .1),
        ["lightY"] = new("Свет Y", -8, 8, 5, .1),
        ["lightZ"] = new("Свет Z", -8, 8, 4, .1),
        ["power"] = new("Яркость", 0, 3, 1, .05),
        ["fillX"] = new("Свет II · X", -8, 8, 4, .1),
        ["fillY"] = new("Свет II · Y", -8, 8, 2, .1),
        ["fillZ"] = new("Свет II · Z", -8, 8, 1, .1),
        ["fillPower"] = new("Голубой", 0, 3, 0, .05),
        ["rimX"] = new("Свет III · X", -8, 8, 1, .1),
        ["rimY"] = new("Свет III · Y", -8, 8, 4, .1),
        ["rimZ"] = new("Свет III · Z", -8, 8, -4, .1),
        ["rimPower"] = new("Янтарный", 0, 3, 0, .05),
        ["water"] = new("Уровень", -2.5, 1, -1, .05),
        ["waves"] = new("Волны", 0, 1, .3, .01),
        ["wind"] = new("Ветер X", -4, 4, 0, .1),
        ["fall"] = new("Осадки", 0, 1, 0, .01),
        ["gravity"] = new("Гравитация", 0, 20, 9.8, .1)
    };

    public bool Ocean { get; set; }
    public bool Snow { get; set; }
    public Dictionary<string, double> Values { get; init; } = new();
    internal double this[string key] => Values.GetValueOrDefault(key, Ranges[key].Default);
    internal World Copy() => this with { Values = new(Values) };
    internal void Validate()
    {
        foreach (var (key, value) in Values)
            if (!Ranges.TryGetValue(key, out var r) || !double.IsFinite(value) || value < r.Min || value > r.Max)
                throw new InvalidDataException("Проверьте настройки окружения.");
    }

    internal double Surface(double x, double z, double t)
    {
        double phase = t * (1 + Math.Abs(this["wind"]) * .35);
        return this["water"] + this["waves"] * (
            .32 * Math.Sin(2.4*x + 1.1*z - 2*phase) + .17 * Math.Sin(3.3*z - x + 2.5*phase)
            + .07 * Math.Sin(6*x + 4*z - 4*phase));
    }

    internal (double X, double Y) Drop(int i, double t)
    {
        static double Wrap(double n) => n - Math.Floor(n);
        return (Wrap(i*.75487766 + this["wind"]*t*.07 + (Snow ? .015*Math.Sin(i+t*2) : 0)),
                Wrap(i*.56984029 + t*(Snow ? .15 : 1.2)*(1+i%7*.06)));
    }
}

// Shared by the WPF design view and the output worker. No wall clock or sensor I/O here.
internal sealed class Dynamics
{
    private readonly Dictionary<string, BodyState> states = new();
    private BodyState[] bodies = [];
    internal ReadOnlySpan<BodyState> Bodies => bodies;
    private readonly PhysicsSolver solver = new();
    private const double Tick = 1d / 120;
    private double pending;
    private bool movingBodies, initialized;
    internal Patch Graph { get; private set; } = null!;
    internal World Environment { get; private set; } = new();
    internal double Time { get; private set; }
    internal BodyState this[string id] => states[id];

    internal static List<Part> Order(Scene scene)
    {
        var list = new List<Part>();
        var pending = new HashSet<string>();
        var done = new HashSet<string>();
        foreach (var part in scene.Objects) Visit(part);
        return list;

        void Visit(Part p)
        {
            if (done.Contains(p.Id)) return;
            if (!pending.Add(p.Id)) throw new InvalidDataException("Циклическая связь объектов.");
            if (p.Parent != null)
            {
                if (p.Body != "fixed") throw new InvalidDataException("Связанный объект должен быть закреплён.");
                Visit(scene.Objects.Find(x => x.Id == p.Parent) ?? throw new InvalidDataException("Нет родителя."));
            }
            list.Add(p);
            done.Add(p.Id);
        }
    }

    internal void Reset(Scene scene)
    {
        Time = pending = 0;
        initialized = false;
        Graph = new Patch(scene);
        Environment = scene.World.Copy();
        states.Clear();
        bodies = Order(scene).Select(p => states[p.Id] = new(p)).ToArray();
        movingBodies = Array.Exists(bodies, b => b.Part.Body != "fixed");
    }

    internal static bool Moving(Scene s, IReadOnlyDictionary<string,double?> sample) =>
        Patch.Animated(s.Nodes) || s.World["fall"] > 0 || s.World.Ocean && s.World["waves"] > 0 ||
        s.Objects.Any(p => p.Geometry?.Asset?.Clips.Length > 0 || p.Tracks.Count != 0 || p.Body != "fixed" || p.Evaluate("spin", sample) != 0);

    private static readonly Dictionary<string,string> WorldPorts = World.Ranges.Keys.ToDictionary(k=>k, k=>"world."+k);

    internal void Step(World w, IReadOnlyDictionary<string,double?> sample, double elapsed, bool playing = false)
    {
        double dt = double.IsFinite(elapsed) ? Math.Clamp(elapsed, 0, .1) : 0;
        if (!movingBodies || dt == 0)
            Evaluate(w, sample, dt, playing);
        else
        {
            if (!initialized) Evaluate(w, sample, 0, playing);
            pending += dt;
            // Keep the fractional tick. Tracks, graph filters and waves use the same timeline
            // as contacts, even when several physics ticks belong to one displayed frame.
            while (pending + 1e-12 >= Tick)
            {
                pending = Math.Max(0, pending - Tick);
                Evaluate(w, sample, Tick, playing);
                solver.Step(bodies, Environment, Time, Tick);
            }
        }

        foreach (var b in bodies)
        {
            // Render attachments in parent order. Never feed an inherited pose back into
            // the solver, and keep the original position-only link as the default.
            b.WorldRotation=b.Rotation;
            if (b.Part.Parent is string parent)
            {
                var anchor=states[parent];
                var offset=b.Origin;
                if (b.Part.FollowRotation)
                {
                    offset=anchor.WorldRotation.Transform(offset);
                    b.WorldRotation.Append(anchor.WorldRotation);
                }
                b.Position=anchor.Position+offset;
            }
            var m = Matrix3D.Identity;
            m.Scale(b.Half * 2);
            m.Append(b.WorldRotation);
            m.Translate(b.Position);
            b.Matrix = m;
        }
    }

    private void Evaluate(World w, IReadOnlyDictionary<string,double?> sample, double dt, bool playing)
    {
        Time += dt;
        Graph.Update(sample, Time, dt, playing);
        Environment.Ocean = w.Ocean;
        Environment.Snow = w.Snow;
        foreach (var (key,range) in World.Ranges)
            Environment.Values[key] = Math.Clamp(Graph.Resolve(WorldPorts[key]) ?? w[key], range.Min, range.Max);
        foreach (var b in bodies)
        {
            var p = b.Part;
            b.Driven.Clear();
            foreach (var (key, range) in Catalog.Properties)
            {
                double? value = Graph.Resolve(b.Ports[key]) ?? p.Linked(key,sample);
                if (!value.HasValue && p.Tracks.TryGetValue(key,out var tr)) value = tr.At(p.Base(key),Time);
                // Only a live driver replaces the separate GLB materials for this frame.
                if (value.HasValue) b.Driven.Add(key);
                b.Current[key] = Math.Clamp(value ?? p.Base(key),range.Min,range.Max);
            }
            b.ClipTime += dt * b["speed"];
            b.Glow = b["glow"];
            b.Configure(dt, movingBodies, playing);
            if (!b.Started && p.Body == "float" && Environment.Ocean)
                PhysicsSolver.PlaceInWater(b, Environment, Time);
            b.Started = true;
        }
        initialized = true;
    }
}
