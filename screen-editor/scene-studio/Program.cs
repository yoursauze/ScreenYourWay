using System.IO;
using System.Globalization;
using System.Text.Json;
using System.Windows;

namespace JungleScreen.Scenes;

internal static class Program
{
    internal static string Startup => File.Exists(Library.Catalog[0].Path) ? Library.Catalog[0].Path : Example;
    internal static string StartupName => Startup==Example ? "Орбита" : Library.Catalog[0].Title;
    internal static string Pulse => Path.Combine(AppContext.BaseDirectory, "Pulse.screenscene");
    internal static string Tide => Path.Combine(AppContext.BaseDirectory, "Tide.screenscene");
    internal static string Example => Path.Combine(AppContext.BaseDirectory, "Orbit.screenscene");

    internal static Dictionary<string, Dictionary<string, double>> Evaluate(Scene scene, string[] arguments)
        => Evaluate(scene,arguments,out _);

    private static Dictionary<string, Dictionary<string,double>> Evaluate(Scene scene,string[] arguments,out World environment)
    {
        Dictionary<string, double?> sample = new();
        foreach (var argument in arguments)
        {
            var pair = argument.Split('=');
            if (pair.Length != 2 || !Catalog.Signals.TryGetValue(pair[0], out var signal)
                || !double.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                || !double.IsFinite(value) || value < signal.Min || value > signal.Max || !sample.TryAdd(pair[0], value))
                throw new ArgumentException("Ожидается уникальный сигнал из каталога, например cpu.load=50");
        }
        var dynamics = new Dynamics();
        dynamics.Reset(scene);
        dynamics.Step(scene.World, sample, 0);
        environment=dynamics.Environment;
        return scene.Objects.ToDictionary(p => p.Id, p => dynamics[p.Id].Current);
    }

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            switch (args)
            {
                case ["--catalog"]:
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        Catalog.Version, Catalog.Limit, Catalog.Shapes, Catalog.Properties, Catalog.Signals, world = World.Ranges, operations = Patch.Operations, landscapes = Scenery.Kinds,
                        import = new { shape = "mesh", format = "GLB", vertices = 40000, triangles = 40000 }
                    }, Scene.Json));
                    return 0;
                case ["--validate", var file]:
                    var scene = Scene.Read(file);
                    Console.WriteLine($"OK v{scene.Version}, objects={scene.Objects.Count}");
                    return 0;
                case ["--import-glb", var model, var output]:
                    var geometry = Glb.Read(model);
                    var part = new Part("mesh-1", "mesh", "Модель", geometry.Asset == null ? "#78AFFF" : "#FFFFFF") { Geometry = geometry };
                    new Scene(Catalog.Version, [part]).Save(output, overwrite: false);
                    return 0;
                case ["--evaluate-world", var environmentPath, .. var parameters]:
                    Evaluate(Scene.Read(environmentPath),parameters,out World environment);
                    Console.WriteLine(JsonSerializer.Serialize(environment,Scene.Json));
                    return 0;
                case ["--evaluate", var path, .. var inputs]:
                    Console.WriteLine(JsonSerializer.Serialize(Evaluate(Scene.Read(path), inputs), Scene.Json));
                    return 0;
#if STUDIO_CHECK
                case ["--qa", var dir]:
                    Checks.Run(dir);
                    return 0;
#endif
                case []:
                case ["--demo"]:
                    return new Application().Run(new StudioWindow(Scene.Read(Startup),demo:args.Length!=0,sceneTitle:StartupName));
                default:
                    throw new ArgumentException("SceneStudio [--demo | --evaluate-world file.screenscene [cpu.load=50 ...] | --catalog | --import-glb model.glb out.screenscene | --validate file.screenscene | --evaluate file.screenscene [cpu.load=50 ...]]");
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            if (args.Length == 0 || args is ["--demo"]) MessageBox.Show(ex.Message, "SceneStudio");
            return 1;
        }
    }
}
