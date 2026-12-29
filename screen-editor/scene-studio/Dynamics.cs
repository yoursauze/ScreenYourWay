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

internal sealed class BodyState(Part part)
{
    internal Vector3D Position, Velocity, Origin;
    internal double Angle, Radius, Weight;
    internal bool Started;
    internal Matrix3D Matrix;
    internal readonly Part Part = part;
    internal double Glow;
}

// Shared by the WPF design view and the output worker. No wall clock or sensor I/O here.
internal sealed class Dynamics
{
    private readonly Dictionary<string, BodyState> states = new();
    private BodyState[] bodies = [];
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
        Time = 0;
        states.Clear();
        bodies = Order(scene).Select(p => states[p.Id] = new(p)).ToArray();
    }

    internal static bool Moving(Scene s, IReadOnlyDictionary<string,double?> sample) =>
        s.World["fall"] > 0 || s.World.Ocean && s.World["waves"] > 0 ||
        s.Objects.Any(p => p.Tracks.Count != 0 || p.Body != "fixed" || p.Evaluate("spin", sample) != 0);

    internal void Step(World w, IReadOnlyDictionary<string,double?> sample, double elapsed)
    {
        double dt = Math.Clamp(elapsed, 0, .1);
        Time += dt;
        foreach (var b in bodies)
        {
            var p = b.Part;
            double Get(string key) => Value(b, key);
            b.Weight = p.Body == "fixed" ? 0 : 1 / Get("mass");
            b.Radius = Get("size") * .5;
            b.Glow = Get("glow");
            b.Angle = (b.Angle + Get("spin") * dt) % 360;
            var origin = new Vector3D(Get("x"), Get("y"), Get("z"));
            if (b.Weight == 0 || !b.Started)
            {
                b.Position = origin;
                if (p.Body == "float" && w.Ocean)
                    b.Position.Y = w.Surface(origin.X, origin.Z, Time) + b.Radius*.3 - w["gravity"]/(65*b.Weight);
                b.Started = true;
            }
            else b.Position += origin - b.Origin;
            b.Origin = origin;
        }

        int steps = (int)Math.Ceiling(dt*120);
        for (int step = 0; step < steps; step++)
        {
            double h = dt / steps;
            foreach (var b in bodies)
            {
                if (b.Weight == 0) continue;
                double drag = Value(b, "drag") * b.Weight;
                double lift = 0;
                if (w.Ocean && b.Part.Body == "float")
                {
                    double depth = w.Surface(b.Position.X, b.Position.Z, Time) - b.Position.Y + b.Radius*.3;
                    lift = Math.Max(0, depth * 65 - b.Velocity.Y * 8) * b.Weight;
                }
                b.Velocity += new Vector3D((w["wind"] - b.Velocity.X)*drag, lift - w["gravity"], 0) * h;
                b.Velocity *= 1 - .24*h;
                b.Position += b.Velocity*h;
            }
            for (int i = 0; i < bodies.Length; i++)
            {
                var a = bodies[i];
                if (a.Part.Parent != null) continue;
                for (int j = 0; j < i; j++)
                {
                    var b = bodies[j];
                    double sum = a.Weight + b.Weight;
                    if (sum == 0 || b.Part.Parent != null) continue;
                    var delta = a.Position - b.Position;
                    double distance = delta.Length, overlap = a.Radius + b.Radius - distance;
                    if (overlap <= 0) continue;
                    var n = distance > 1e-8 ? delta/distance : new Vector3D(1,0,0);
                    a.Position += n*(overlap*a.Weight/sum);
                    b.Position -= n*(overlap*b.Weight/sum);
                    double impact = Math.Min(0, Vector3D.DotProduct(a.Velocity-b.Velocity, n));
                    double impulse = -impact*(1 + Math.Min(Value(a,"bounce"), Value(b,"bounce")))/sum;
                    a.Velocity += n*(impulse*a.Weight);
                    b.Velocity -= n*(impulse*b.Weight);
                }
            }
            foreach (var b in bodies)
            {
                if (b.Weight == 0) continue;
                double bounce = Value(b, "bounce");
                var v = b.Velocity;
                var pos = b.Position;
                double x = Math.Clamp(pos.X, -5+b.Radius, 5-b.Radius);
                double y = Math.Clamp(pos.Y, -2.5+b.Radius, 3);
                double z = Math.Clamp(pos.Z, -4+b.Radius, 4-b.Radius);
                b.Position = new(x,y,z);
                b.Velocity = new(x == pos.X ? v.X : -v.X*bounce, y == pos.Y ? v.Y : -v.Y*bounce,
                    z == pos.Z ? v.Z : -v.Z*bounce);
            }
        }

        foreach (var b in bodies)
        {
            var m = Matrix3D.Identity;
            double size = b.Radius * 2;
            m.Scale(new(size, size * Value(b,"height"), size));
            m.Rotate(new(new Vector3D(1,0,0), Value(b,"tilt")));
            m.Rotate(new(new Vector3D(0,1,0), Value(b,"turn")));
            m.Rotate(new(new Vector3D(0,0,1), Value(b,"roll")));
            m.Rotate(new(new Vector3D(0,1,0), b.Angle));
            var pos = b.Position;
            if (b.Part.Parent != null) pos += states[b.Part.Parent].Position;
            m.Translate(pos);
            b.Matrix = m;
            if (b.Part.Parent != null) b.Position = pos;
        }

        double Value(BodyState b, string key)
        {
            var p = b.Part;
            double value = p.Evaluate(key, sample);
            return p.Tracks.TryGetValue(key, out var tr) ? tr.At(value, Time) : value;
        }
    }
}
