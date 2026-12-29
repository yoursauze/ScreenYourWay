using System.IO;
using System.Text.Json;
using System.Text;
using LibreHardwareMonitor.Hardware;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace JungleScreen.Scenes;

internal static partial class Checks
{
    internal static void Run(string dir)
    {
        Directory.CreateDirectory(dir);
        if (Directory.EnumerateFileSystemEntries(dir).Any())
            throw new IOException("Для проверки выберите пустой каталог результатов.");
        KineticTests();
        PhysicsTests();
        AssetTests(dir);
        var scene = Scene.Read(Program.Example);
        var core = scene.Objects.Single(p => p.Id == "core");
        var link = core.Links["size"];
        Check(link.Map(-1, 0) == 1.1 && link.Map(50, 0) == 1.5 && link.Map(150, 0) == 1.9, "clamp and interpolate");
        Check((link with { From = 2, To = 1 }).Map(75, 0) == 1.25, "inverse");
        Check(core.Evaluate("size", new Dictionary<string, double?>()) == 1.22 &&
            link.Map(double.NaN, 1.22) == 1.22, "missing data restores base");
        var evaluated = Program.Evaluate(scene, ["cpu.load=50", "ram.load=25"]);
        Check(evaluated["core"]["size"] == 1.5 && evaluated["halo"]["tilt"] == 26.5 &&
            evaluated["rim"]["spin"] == 35.5, "CLI and editor share mapping");
        Reject(() => Program.Evaluate(scene, ["cpu.load=10", "cpu.load=20"]));
        Reject(() => Program.Evaluate(scene, ["cpu.load=NaN"]));
        Reject(() => Program.Evaluate(scene, ["unknown.temp=20"]));

        Reject(() => Scene.Parse("""{"version":1,"objects":[],"run":"none"}"""));
        Reject(() => Scene.Parse("""{"version":1,"version":1,"objects":[]}"""));
        Reject(() => Scene.Parse("""{"version":1,"objects":[null]}"""));
        Reject(() => Scene.Parse("""{"version":2,"objects":[]}"""));
        Reject(() => new Scene(1, [core, core]).Validate());
        Reject(() => new Scene(1, [core with { Shape = "missing" }]).Validate());
        Reject(() => new Scene(1, [core with { Values = new() { ["glow"] = 2 } }]).Validate());
        Reject(() => new Scene(1, [core with { Links = new() { ["x"] = link with { Source = "other" } } }]).Validate());
        Reject(() => new Scene(1, [core with { Links = new() { ["x"] = link with { Low = 100 } } }]).Validate());
        Reject(() => new Scene(1, Enumerable.Range(1,33).Select(i => core with { Id = $"test{i}" }).ToList()).Validate());

        using var sensors = new WindowsSignals();
        sensors.Read();
        Thread.Sleep(250);
        var live = sensors.Read();
        Check(live["cpu.load"] is >= 0 and <= 100 && live["ram.load"] is >= 0 and <= 100 &&
            live["ram.free"] >= 0, "Windows CPU and RAM");
        _ = new Application();
        Scene? applied = null;
        var window = new StudioWindow(scene, (snapshot, _, _) => applied = snapshot);
        window.SendScene(window, new());
        Check(applied != null && !ReferenceEquals(applied.Objects[0].Links, core.Links), "separate applied document");
        Check(HardwareReadings.Key(HardwareType.GpuNvidia, SensorType.Load, "GPU Core") == "gpu.load" &&
            HardwareReadings.Key(HardwareType.GpuNvidia, SensorType.Fan, "GPU Fan") == "gpu.fan" &&
            HardwareReadings.Key(HardwareType.Cpu, SensorType.Temperature, "CPU Package") == "cpu.temp" &&
            HardwareReadings.Key(HardwareType.Cpu, SensorType.Temperature, "Unknown") == null, "hardware mapping");
        Check(window.Shape.SelectedItem.ToString() == "Сфера" && window.Source.SelectedItem.ToString() == "Загрузка CPU",
            "readable choices");
        window.Simulate.IsChecked = true;
        window.ModeChanged(window, new());
        var low = Snapshot(window, dir, "low", 1200, 780, 0);
        var high = Snapshot(window, dir, "high", 1200, 780, 100);
        Check(!low.SequenceEqual(high), "signal changes render");
        Check(window.View.Pick(new(window.View.ActualWidth/2, window.View.ActualHeight/2)) == "core", "pick sphere");
        Snapshot(window, dir, "compact", 910, 540, 50);
        window.Preview(window, new());
        var still = Snapshot(window, dir, "preview", 960, 480, 50);
        window.View.Update(scene, new Dictionary<string, double?> { ["cpu.load"] = 50, ["ram.load"] = 50 }, .5);
        var turned = Snapshot(window, dir, "turned", 960, 480, 50);
        Check(!still.SequenceEqual(turned), "rotation at constant load");
        Check(window.View.ActualWidth == 960 && window.View.ActualHeight == 480, "clean preview");
        window.Preview(window, new());
        while (scene.Objects.Count > 0) window.RemovePart(window, new());
        Check(!window.Remove.IsEnabled, "empty state");
        foreach (string shape in Catalog.Shapes.Keys)
        {
            window.Shape.SelectedValue = shape;
            window.AddPart(window, new());
            Check(scene.Objects.Last().Shape == shape, "create " + shape);
        }
        window.PartName.Text = "Башня";
        window.Camera.Value = 23;
        window.Target.SelectedValue = "height";
        window.Source.SelectedValue = "ram.load";
        window.From.Text = "2,5";
        window.To.Text = "0.5";
        window.ApplyLink(window, new());
        var part = scene.Objects.Last();
        Check(part.Links["height"].Map(25, 1) == 2, "manual binding");
        window.High.Text = "0";
        window.ApplyLink(window, new());
        Check(window.Message.Text.Length > 0 && part.Links["height"].High == 100, "invalid draft preserves link");
        var path = Path.Combine(dir, "test.screenscene");
        scene.Save(path);
        scene.Save(path);
        var copy = Scene.Read(path);
        Check(copy.Camera == 23 && copy.Objects.Last().Name == "Башня" &&
            copy.Objects.Last().Links["height"] == part.Links["height"], "save reload");
        window.ClearLink(window, new());
        Check(part.Links.Count == 0, "unlink");
        while (scene.Objects.Count > 0) window.RemovePart(window, new());
        string model = Path.Combine(dir, "triangle.glb");
        WriteModel(model, 2);
        var geometry = Glb.Read(model);
        window.AddModel(geometry);
        scene.Save(path);
        var savedMesh = Scene.Read(path).Objects.Single().Geometry!;
        Check(geometry.Asset == null && savedMesh.Asset == null && savedMesh.Indices.SequenceEqual(new int[]{0,1,2}) &&
            geometry.Positions.Max() == .5f && geometry.Positions.Min() == -.5f, "GLB import, normalize, reload");
        Snapshot(window, dir, "mesh", 1200, 780, 50);
        WriteModel(model, 3);
        Reject(() => Glb.Read(model));
        WriteModel(model, 2, true);
        Reject(() => Glb.Read(model));
        WriteModel(model, 2);
        Reject(() => new GeometryData([0,0,0,1,0,0,0,1,0], [0,1,3]).Validate());
        Reject(() => GeometryData.CheckBudget(40001, 1));
        Check(applied!.Objects.Count == 7, "active output stable while editing");
        window.UndoClick(window, new());
        Check(window.Parts.Items.Count == 0, "undo import");
        window.RedoClick(window, new());
        Check(window.Parts.Items.Count == 1, "redo import");
        window.UndoClick(window, new());
        window.AddPart(window, new());
        Check(!window.Redo.IsEnabled && window.Parts.Items.Count == 1, "new edit drops redo");
        var tide = Scene.Read(Program.Tide);
        var ocean = new StudioWindow(tide, (_,_,_) => {}, demo: true, sceneTitle: "Маяк");
        ocean.EnvironmentPanel.IsExpanded = true;
        Snapshot(ocean, dir, "tide", 1240, 820, 50);
        ocean.Target.SelectedValue = "size";
        ocean.Goal.Text = "1.25";
        ocean.Period.Text = "3";
        ocean.SetTrack(ocean, new());
        Check(tide.Objects[0].Tracks["size"].At(.5, 1.5) == 1.25, "UI animation track");
        ocean.Period.Text = "0";
        ocean.SetTrack(ocean, new());
        Check(tide.Objects[0].Tracks["size"].Seconds == 3, "invalid animation preserves track");
        ocean.Body.SelectedValue = "fixed";
        Check(tide.Objects[0].Body == "fixed", "pin body");
        ocean.UndoClick(ocean,new());
        Check((string)ocean.Body.SelectedValue == "float", "undo pin");
        var sim = new Dynamics();
        tide = Scene.Read(Program.Tide);
        var sample = WindowsSignals.Simulate(50);
        sim.Reset(tide);
        sim.Step(tide.World,sample,0);
        var start = sim["buoy"].Position;
        Check(Math.Abs(start.Y - tide.World.Surface(start.X, start.Z, 0)) < .1, "static buoy starts in water");
        var tower = sim["tower"].Position;
        for (int i=0; i<90; i++) sim.Step(tide.World,sample,1d/30);
        Check(sim["buoy"].Position.X > start.X && sim["tower"].Position == tower, "wind moves only unpinned buoy");
        Check(Math.Abs((sim["cap"].Position - sim["buoy"].Position).Y - .36) < 1e-6, "follow parent");
        var saved = Path.Combine(dir, "sea.screenscene");
        tide.Save(saved);
        var restored = Scene.Read(saved);
        Check(restored.World.Ocean && restored.Objects[1].Parent == "buoy" && restored.Objects[1].Tracks.Count == 1, "world round trip");
        var wrong = tide.Snapshot();
        wrong.World.Values["waves"] = 20;
        Reject(wrong.Validate);
        Check(tide.World["waves"] < 1, "history isolation");
        wrong = tide.Snapshot();
        wrong.Objects[0] = wrong.Objects[0] with { Parent = "cap", Body = "fixed" };
        Reject(wrong.Validate);
        wrong.Objects[0] = wrong.Objects[0] with { Parent = "absent" };
        Reject(wrong.Validate);
        var fixedPart = new Part("wall","box","wall","#EEEEFF");
        var ball = new Part("ball","sphere","ball","#66BBFF") { Body="free", Values=new() { ["y"]=2, ["drag"]=0 } };
        sim.Reset(new(1,[fixedPart,ball]));
        for (int i=0; i<150; i++) sim.Step(tide.World,sample,1d/30);
        Check(sim["ball"].Position.Y >= .999 && sim["ball"].Position.X == 0, "collision and zero wind response");
        foreach (var shape in Catalog.Shapes.Keys)
        {
            ModelWriter.Write(fixedPart with {Shape=shape},model);
            Check(Glb.Read(model).Indices.Length == Mesh.For(shape).TriangleIndices.Count, "GLB round trip " + shape);
        }
        GraphTests(dir);
        Console.WriteLine("OK SceneStudio");
    }

    internal static void WriteModel(string path, ushort last, bool external = false)
    {
        var manifest = """
        {"asset":{"version":"2.0"},"buffers":[{"byteLength":42}],
        "bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":6}],
        "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},
        {"bufferView":1,"componentType":5123,"count":3,"type":"SCALAR"}],
        "meshes":[{"primitives":[{"attributes":{"POSITION":0},"indices":1}]}],
        "scenes":[{"nodes":[0]}],"nodes":[{"translation":[11,0,2],"children":[1]},{"mesh":0}]}
        """;
        if (external) manifest = manifest.Replace("\"byteLength\":42", "\"byteLength\":42,\"uri\":\"other.bin\"");
        var bytes = Encoding.UTF8.GetBytes(manifest.PadRight((manifest.Length + 3) & ~3));
        using var output = new BinaryWriter(File.Create(path));
        output.Write(0x46546C67);
        output.Write(2);
        output.Write(28 + bytes.Length + 44);
        output.Write(bytes.Length);
        output.Write(0x4E4F534A);
        output.Write(bytes);
        output.Write(44);
        output.Write(0x004E4942);
        foreach (float component in new float[] { -1,-1,0, 1,-1,0, 0,1,0 }) output.Write(component);
        foreach (ushort index in new ushort[] { 0,1,last,0 }) output.Write(index);
    }

    private static byte[] Snapshot(StudioWindow window, string dir, string name, int width, int height, int signal)
    {
        window.Test.Value = signal;
        var root = window.Layout;
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        using var file = File.Create(Path.Combine(dir, name + ".png"));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(file);
        var point = window.View.TranslatePoint(new Point(), root);
        var region = new Int32Rect((int)point.X, (int)point.Y, (int)window.View.ActualWidth, (int)window.View.ActualHeight);
        var pixels = new byte[region.Width * region.Height * 4];
        bitmap.CopyPixels(region, pixels, region.Width * 4, 0);
        return pixels;
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or ArgumentException) { return; }
        throw new Exception("Invalid scene accepted");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception(label);
        Console.WriteLine("OK " + label);
    }
}
