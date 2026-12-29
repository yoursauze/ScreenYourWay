using System.IO;
using System.Text.RegularExpressions;

namespace JungleScreen.Scenes;

// Named ports form a DAG. Inputs are raw units, outputs are limited at the destination.
internal record PatchNode(string Id, string Op, string A, string B = "", double Low = 0, double High = 1, string Target = "");

internal sealed class Patch
{
    internal static readonly Dictionary<string,string> Operations = new()
    {
        ["map"]="Диапазон → 0…1", ["scale"]="0…1 → диапазон", ["add"]="Сумма", ["mul"]="Умножение",
        ["max"]="Максимум", ["min"]="Минимум", ["wave"]="Волна · период и фаза", ["smooth"]="Сглаживание, с",
        ["switch"]="Порог · ниже / выше", ["invert"]="Инверсия 1 − A"
    };

    internal static bool Binary(string op) => op is "add" or "mul" or "min" or "max";
    internal static IEnumerable<string> Sources => Catalog.Signals.Keys.Append("time").Append("one");
    internal static IEnumerable<string> Targets(Scene s) =>
        World.Ranges.Keys.Select(k => "world." + k)
        .Concat(s.Objects.SelectMany(p => Catalog.Properties.Keys.Select(k => p.Id + "." + k)));

    private readonly List<PatchNode> sorted = [];
    private readonly Dictionary<string,double?> ports = new();
    private readonly Dictionary<string,string> outputs = new();
    private readonly Dictionary<string,double> memory = new();
    internal static bool Animated(PatchNode[] nodes) => Array.Exists(nodes,n =>
        n.A == "time" || n.B == "time" || n.Op == "smooth" || n.Target == "world.fall" ||
        n.Target == "world.waves" || n.Target.EndsWith(".spin", StringComparison.Ordinal));
    internal double? Read(string key) => ports.GetValueOrDefault(key);
    internal double? Resolve(string key) => outputs.TryGetValue(key,out var id) ? Read(id) : null;

    internal Patch(Scene s)
    {
        if (s.Nodes.Length == 0) return;
        if (s.Nodes.Length > 64 || s.Objects.Any(p => p.Id == "world")) throw new InvalidDataException("До 64 узлов. ID world зарезервирован для среды.");
        var ids = new Dictionary<string,PatchNode>();
        var targets = Targets(s).ToHashSet();
        foreach (var n in s.Nodes)
        {
            if (n == null || !Regex.IsMatch(n.Id, @"\A[a-zA-Z0-9_-]{1,32}\z") || !ids.TryAdd(n.Id,n) ||
                Sources.Contains(n.Id) || !Operations.ContainsKey(n.Op) || !double.IsFinite(n.Low) || !double.IsFinite(n.High) ||
                Math.Abs(n.Low)>1e6 || Math.Abs(n.High)>1e6 || n.Op == "map" && n.Low >= n.High ||
                n.Op is "smooth" or "wave" && n.Low < .01 || !Binary(n.Op) && n.B != "")
                throw new InvalidDataException("Проверьте ID, входы и границы узла. Период и время сглаживания должны быть положительными.");
            if (n.Target != "" && (!targets.Contains(n.Target) || !outputs.TryAdd(n.Target,n.Id)))
                throw new InvalidDataException("Свойство отсутствует или уже имеет выход узла.");
        }
        var pending = new HashSet<string>();
        var done = Sources.ToHashSet();
        foreach (var n in s.Nodes) Visit(n.Id);
        void Visit(string id)
        {
            if (done.Contains(id)) return;
            if (!pending.Add(id) || !ids.TryGetValue(id,out var n))
                throw new InvalidDataException("Цикл или отсутствующий вход в схеме.");
            Visit(n.A);
            if (Binary(n.Op)) Visit(n.B);
            sorted.Add(n);
            pending.Remove(id);
            done.Add(id);
        }
    }

    internal void Update(IReadOnlyDictionary<string,double?> sample, double time, double dt, bool playing = false)
    {
        if (sorted.Count == 0) return;
        foreach (var signal in Catalog.Signals.Keys)
            ports[signal] = sample.GetValueOrDefault(signal) is double v && double.IsFinite(v) ? v : null;
        ports["time"] = double.IsFinite(time) ? time : null;
        ports["one"] = 1;
        foreach (var n in sorted)
        {
            double? result = null;
            if (Read(n.A) is double a)
            {
                double? b = Read(n.B);
                result = n.Op switch
                {
                    "map" => Math.Clamp((a-n.Low)/(n.High-n.Low),0,1),
                    "scale" => n.Low + Math.Clamp(a,0,1)*(n.High-n.Low),
                    "wave" => .5 - .5*Math.Cos(Math.Tau*(a/n.Low + n.High)),
                    "add" => a+b, "mul" => a*b, "invert" => 1-a,
                    "max" when b.HasValue => Math.Max(a,b.Value),
                    "min" when b.HasValue => Math.Min(a,b.Value),
                    "smooth" when dt == 0 && !playing => a,
                    "smooth" => a + (memory.GetValueOrDefault(n.Id,a)-a)*Math.Exp(-dt/n.Low),
                    "switch" => a >= n.Low ? n.High : 0,
                    _ => null
                };
            }
            // A port can feed both a constrained property and further arithmetic.
            ports[n.Id] = result is double r && double.IsFinite(r) ? r : null;
            if (n.Op == "smooth")
            {
                if (ports[n.Id] is double value) memory[n.Id] = value;
                else memory.Remove(n.Id);
            }
        }
    }
}
