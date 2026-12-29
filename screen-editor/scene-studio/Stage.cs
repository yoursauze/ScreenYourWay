using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace JungleScreen.Scenes;

internal sealed class Stage : Viewport3D
{
    private sealed record Entry(Drawable Item, GeometryModel3D Model)
    {
        internal ClipCursor Playback;
    }
    private readonly List<Entry> models = [];
    private readonly PointLight fill = new(), rim = new();
    private readonly Dynamics dynamics = new();
    private readonly PointLight key = new();
    private MeshGeometry3D? water;
    private readonly GeometryModel3D sea = new();
    internal double Value(string id,string key) => dynamics[id][key];
    internal World Environment => dynamics.Environment;
    internal double Time => dynamics.Time;
    private readonly Model3DGroup world = new();

    public Stage()
    {
        ClipToBounds = true;
        Children.Add(new ModelVisual3D { Content = world });
        // Preserve the central subject on both landscape and portrait viewports.
        SizeChanged += (_, _) => Aim(Yaw);
        Aim(0);
    }

    private double Yaw { get; set; }
    internal void Aim(double degrees)
    {
        Yaw = degrees;
        double a = degrees * Math.PI / 180;
        var eye = new Point3D(10 * Math.Sin(a), 3.2, 10 * Math.Cos(a));
        Camera = new OrthographicCamera(eye, new Point3D() - eye, new(0, 1, 0),
            Math.Max(6, ActualWidth / Math.Max(1, ActualHeight) * 5.2));
    }

    internal string? Pick(Point point)
    {
        if (VisualTreeHelper.HitTest(this, point) is not RayMeshGeometry3DHitTestResult hit) return null;
        return models.FirstOrDefault(x => x.Model == hit.ModelHit)?.Item.Part.Id;
    }

    internal void Build(Scene scene, bool reset = false)
    {
        dynamics.Reset(scene);
        world.Children.Clear();
        models.Clear();
        world.Children.Add(new AmbientLight(Color.FromRgb(54, 60, 82)));
        world.Children.Add(key);
        world.Children.Add(fill);
        world.Children.Add(rim);
        key.QuadraticAttenuation = .01;
        key.ConstantAttenuation = .55;
        water = null;
        if (scene.World.Ocean)
        {
            water = Ocean.Grid(64, 34);
            sea.Geometry = water;
            var surface = new MaterialGroup();
            surface.Children.Add(new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(14,101,135))));
            surface.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromRgb(131,237,255)), 32));
            sea.Material = sea.BackMaterial = surface;
            world.Children.Add(sea);
        }
        world.Children.Add(new DirectionalLight(Color.FromRgb(134, 139, 255), new(-4, 1, 2)));
        foreach (var p in scene.Objects)
        foreach (var item in Drawable.Split(p))
        {
            var material = new MaterialGroup();
            material.Children.Add(new DiffuseMaterial(new SolidColorBrush()));
            material.Children.Add(new SpecularMaterial(new SolidColorBrush(),45));
            material.Children.Add(new EmissiveMaterial(new SolidColorBrush()));
            if (item.Texture != null)
            {
                var brush = new ImageBrush(Picture.Decode(item.Texture)) { TileMode=TileMode.Tile,
                    ViewportUnits=BrushMappingMode.RelativeToBoundingBox, Stretch=Stretch.Fill };
                material.Children.Add(new DiffuseMaterial(brush));
            }
            var model = new GeometryModel3D(item.Geometry, material);
            if (p.Geometry != null) model.BackMaterial = material;
            models.Add(new(item,model));
            world.Children.Add(model);
        }
    }

    internal void Update(Scene scene, IReadOnlyDictionary<string, double?> sample, double elapsed = 0, bool playing = false)
    {
        var w = scene.World;
        dynamics.Step(w, sample, elapsed, playing);
        w = dynamics.Environment;
        Place(fill,new(w["fillX"],w["fillY"],w["fillZ"]),(float)w["fillPower"],.32f,.65f,1);
        Place(rim,new(w["rimX"],w["rimY"],w["rimZ"]),(float)w["rimPower"],1,.48f,.16f);
        static void Place(PointLight light,Point3D position,float power,float r,float g,float b)
        {
            light.Position=position;
            light.Color=Color.FromScRgb(1,r*power,g*power,b*power);
            light.QuadraticAttenuation=.045;
            light.ConstantAttenuation=.6;
        }
        key.Position = new(w["lightX"], w["lightY"], w["lightZ"]);
        float intensity = (float)w["power"];
        key.Color = Color.FromScRgb(1, intensity, intensity, intensity);
        if (water != null)
        {
            var points = water.Positions.Clone();
            for (int i = 0; i < points.Count; i++)
            {
                var a = points[i];
                points[i] = new(a.X, w.Surface(a.X, a.Z, dynamics.Time), a.Z);
            }
            water.Positions = points;
        }
        foreach (var entry in models)
        {
            var (item,model) = entry;
            var state = dynamics[item.Part.Id];
            Span<System.Numerics.Vector3> normals = item.Surface?.Normals == null ? default : item.Normals;
            if (entry.Playback.Advance(item,state.ClipTime,normals))
            {
                var collection = new Point3DCollection(item.Points.Length);
                foreach (var pt in item.Points) collection.Add(new(pt.X,pt.Y,pt.Z));
                item.Geometry.Positions = collection;
                if (!normals.IsEmpty)
                {
                    var directions = new Vector3DCollection(normals.Length);
                    foreach (var n in normals) directions.Add(new(n.X,n.Y,n.Z));
                    item.Geometry.Normals = directions;
                }
            }
            if (model.Transform.Value != state.Matrix) model.Transform = new MatrixTransform3D(state.Matrix);
            var material = (MaterialGroup)model.Material;
            var color = item.ColorOf(state);
            var diffuse = (SolidColorBrush)((DiffuseMaterial)material.Children[0]).Brush;
            diffuse.Color=color;
            var specular=(SpecularMaterial)material.Children[1];
            double metal=item.Factor(state,"metal",item.Surface?.Metal ?? 0);
            ((SolidColorBrush)specular.Brush).Color=Color.FromRgb(180,214,233);
            specular.SpecularPower = 2+145*Math.Pow(1-item.Factor(state,"rough",item.Surface?.Rough ?? .45f),2);
            specular.Brush.Opacity = .4+.6*metal;
            var emission=(SolidColorBrush)((EmissiveMaterial)material.Children[2]).Brush;
            emission.Color=color;
            emission.Opacity=state.Glow;
            if (material.Children.Count>3)
            {
                var brush=(ImageBrush)((DiffuseMaterial)material.Children[3]).Brush;
                double tile=1/state["tiling"];
                brush.Viewport=new Rect(-state["u"]*tile,-state["v"]*tile,tile,tile);
                brush.Opacity=state["mix"];
                diffuse.Opacity=1-state["mix"];
            }
        }
    }
}

internal static class Ocean
{
    internal static MeshGeometry3D Grid(int width, int depth)
    {
        var grid = new MeshGeometry3D();
        for (int j = 0; j <= depth; j++)
        for (int i = 0; i <= width; i++)
        {
            int k = grid.Positions.Count;
            grid.Positions.Add(new(24d*i/width-12, 0, 24d*j/depth-12));
            if (i == 0 || j == 0) continue;
            int a = k-width-2;
            foreach (int id in new[] {a,k-1,k,a,k,a+1}) grid.TriangleIndices.Add(id);
        }
        return grid;
    }
}

internal static class Mesh
{
    [ThreadStatic] private static Dictionary<string, MeshGeometry3D>? cache;

    internal static MeshGeometry3D For(string shape)
    {
        cache ??= new();
        if (cache.TryGetValue(shape, out var cached)) return cached;
        var mesh = new MeshGeometry3D();
        if (shape == "box")
        {
            Vector3D[] axes = [new(1, 0, 0), new(0, 1, 0), new(0, 0, 1)];
            for (int i = 0; i < 3; i++)
            foreach (int sign in new[] { -1, 1 })
            {
                var n = axes[i] * sign;
                int start = mesh.Positions.Count;
                foreach (var (u, v) in new[] { (-1,-1), (1,-1), (1,1), (-1,1) })
                {
                    var offset = n + axes[(i + 1) % 3] * u + axes[(i + 2) % 3] * v * sign;
                    mesh.Positions.Add(new Point3D() + offset * .5);
                    mesh.Normals.Add(n);
                    mesh.TextureCoordinates.Add(new((u+1)*.5,(1-v)*.5));
                }
                Quad(start, start + 1, start + 2, start + 3);
            }
        }
        else
        {
            // Revolve the profile about Y. Duplicate the cylinder rims for sharp cap normals.
            const int segments = 64;
            int rows = shape switch { "ring" => 16, "sphere" => 32, "cylinder" => 5, _ => throw new ArgumentException(shape) };
            for (int j = 0; j <= rows; j++)
            {
                double t = (double)j / rows;
                double v = shape == "ring" ? t * Math.Tau : (t - .5) * Math.PI;
                double nr = Math.Cos(v), ny = Math.Sin(v);
                double r = shape == "ring" ? .47 + nr * .03 : nr * .5;
                double y = shape == "ring" ? ny * .03 : ny * .5;
                if (shape == "cylinder")
                {
                    r = j is 0 or 5 ? 0 : .5;
                    y = j < 3 ? -.5 : .5;
                    nr = j is 2 or 3 ? 1 : 0;
                    ny = nr == 1 ? 0 : Math.Sign(y);
                }
                for (int i = 0; i <= segments; i++)
                {
                    var (s, c) = Math.SinCos(i * Math.Tau / segments);
                    mesh.Positions.Add(new(r*c, y, r*s));
                    mesh.Normals.Add(new(nr*c, ny, nr*s));
                    mesh.TextureCoordinates.Add(new((double)i/segments,shape=="cylinder" ? .5-y : 1-t));
                    if (i==segments || j == 0 || (shape == "cylinder" && j is 2 or 4)) continue;
                    int a = (j-1)*(segments+1) + i, b = a+1;
                    Quad(a, a+segments+1, b+segments+1, b);
                }
            }
        }
        mesh.Freeze();
        return cache[shape] = mesh;

        void Quad(int a, int b, int c, int d)
        {
            foreach (int index in new[] { a,b,c,a,c,d }) mesh.TriangleIndices.Add(index);
        }
    }
}
