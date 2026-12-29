using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace JungleScreen.Scenes;

internal static partial class Checks
{
    private static void AssetTests(string dir)
    {
        PowerGraph(dir);
        MaterialSignals();
        RigidClips();

        var image = new PngBitmapEncoder();
        byte[] pixels = [0,0,255,255, 0,255,0,255, 255,0,0,255, 255,255,255,255];
        image.Frames.Add(BitmapFrame.Create(BitmapSource.Create(2,2,96,96,PixelFormats.Bgra32,null,pixels,8)));
        using var png = new MemoryStream();
        image.Save(png);
        var bytes = TriangleAsset();
        var file = Path.Combine(dir,"uv.glb");
        File.WriteAllBytes(file,bytes);
        var part = new Part("tile","mesh","Плитка","#FFFFFF") { Geometry=Glb.Read(file), Texture=png.ToArray() };
        var path = Path.Combine(dir,"uv.screenscene");
        new Scene(1,[part]).Save(path);
        var reopened = Scene.Read(path).Objects.Single();
        var item = Drawable.Split(reopened).Single();
        Vector2[] uv = [new(1,1),new(0,1),new(1,0)];
        Check(item.Surface?.UV?.SequenceEqual(uv) == true &&
            item.Geometry.TextureCoordinates.Select(p=>new Vector2((float)p.X,(float)p.Y)).SequenceEqual(uv) &&
            item.Texture != null && item.Texture.SequenceEqual(png.ToArray()) && Picture.Pixels(item.Texture)==4,
            "mirrored UV0 with a replacement 2x2 PNG survives scene reload");
        Check(item.Surface!.Normals?.Length == 3 && Matches(item.Geometry.Normals,new(.6f,0,.8f)),
            "authored normals survive reload without materials or clips");
        var export = Path.Combine(dir,"uv-export.glb");
        ModelWriter.Write(reopened,export);
        Check(File.ReadAllBytes(export).SequenceEqual(bytes) &&
            Glb.Read(export).Asset?.Surfaces.Single().UV?.SequenceEqual(uv) == true,
            "export preserves the source GLB without baking the replacement");
        Check(Glb.Parse(TriangleAsset(normals:false)).Asset?.Surfaces.Single().UV?.SequenceEqual(uv) == true &&
            Glb.Parse(TriangleAsset(uv:false)).Asset?.Surfaces.Single().Normals?.Length == 3,
            "either UV0 or NORMAL alone retains the asset");
        var reflected = Glb.Parse(TriangleAsset(reflected:true)).Asset!.Surfaces.Single().Mesh();
        var ids = reflected.TriangleIndices;
        var points = reflected.Positions;
        Check(Vector3D.CrossProduct(points[ids[1]]-points[ids[0]],points[ids[2]]-points[ids[0]]).Z > 0 &&
            Matches(reflected.Normals,Vector3.Normalize(new(-.3f,0,.8f))),
            "reflected node preserves winding and inverse-transpose normals");
    }

    private static bool Matches(Vector3DCollection normals, Vector3 expected) =>
        normals.Count == 3 && normals.All(n =>
            Vector3.Distance(new((float)n.X,(float)n.Y,(float)n.Z),expected) < 1e-5f);

    private static void RigidClips()
    {
        foreach (var channel in new[] { "translation", "scale", "rotation" })
        foreach (bool authored in new[] { true, false })
        {
            var part = new Part("tile","mesh","Плитка","#FFFFFF")
                { Geometry=Glb.Parse(TriangleAsset(normals:authored,channel:channel)) };
            var item = Drawable.Split(part).Single();
            item.Advance(0);
            float start = item.Points[1].X;
            float cosine = MathF.Sqrt(.5f); // Halfway through a 90° turn about Z.
            float delta = channel=="rotation" ? cosine-1 : 1;
            Vector3 expected = !authored ? Vector3.UnitZ : channel switch
            {
                "scale" => Vector3.Normalize(new(.3f,0,.8f)),
                "rotation" => new(.6f*cosine,.6f*cosine,.8f),
                _ => new(.6f,0,.8f)
            };
            Check(item.Advance(1) && Math.Abs(item.Points[1].X-start-delta)<1e-5 && !item.Advance(1) &&
                item.Normals.Length==3 && item.Normals.All(n=>Vector3.Distance(n,expected)<1e-5f),
                $"rigid {channel}, authored normals={authored}");

            var scene = new Scene(1,[part]);
            var stage = new Stage();
            stage.Build(scene);
            var sample = new Dictionary<string,double?>();
            for (int i=0; i<10; i++) stage.Update(scene,sample,.1,true);
            var group = (Model3DGroup)((ModelVisual3D)stage.Children[0]).Content;
            var mesh = (MeshGeometry3D)group.Children.OfType<GeometryModel3D>().Single().Geometry;
            Check(Math.Abs(mesh.Positions[1].X-start-delta)<1e-5 &&
                (authored ? Matches(mesh.Normals,expected) : mesh.Normals.Count == 0),
                $"WPF rigid {channel}, authored normals={authored}");
        }
    }

    private static void MaterialSignals()
    {
        var part = new Part("tile","mesh","Плитка","#FFFFFF")
        {
            Geometry=Glb.Parse(TriangleAsset(materials:true)),
            Links=new() { ["metal"]=new("cpu.load",0,100,0,1), ["rough"]=new("cpu.load",0,100,.04,1) }
        };
        var scene = new Scene(1,[part]) { Nodes=[
            new("m","map","gpu.load",High:100,Target:"tile.metal"),
            new("r","map","gpu.load",High:100,Target:"tile.rough")] };
        scene.Validate();
        var sim = new Dynamics();
        sim.Reset(scene);
        var items = Drawable.Split(part).ToArray();
        var sample = new Dictionary<string,double?> { ["cpu.load"]=35, ["gpu.load"]=60 };
        void Expect(float m0, float m1, float r0, float r1, string label)
        {
            sim.Step(scene.World,sample,0,true);
            var b = sim[part.Id];
            Check(items.Select(i=>i.Factor(b,"metal",i.Surface!.Metal)).SequenceEqual([m0,m1]) &&
                items.Select(i=>i.Factor(b,"rough",i.Surface!.Rough)).SequenceEqual([r0,r1]),label);
        }
        Expect(.6f,.6f,.6f,.6f,"graph overrides material links");
        sample.Remove("gpu.load");
        Expect(.35f,.35f,.376f,.376f,"missing node falls back to live links");
        sample.Clear();
        Expect(.2f,.8f,.3f,.7f,"missing node and link restore each material");
        sample["cpu.load"]=double.NaN;
        sample["gpu.load"]=double.PositiveInfinity;
        Expect(.2f,.8f,.3f,.7f,"non-finite readings release materials");
        sample["gpu.load"]=0;
        Expect(0,0,.04f,.04f,"zero is a live signal and roughness is clamped");
        sample.Clear();
        part.Values["metal"]=.51;
        part.Links.Remove("rough");
        part.Tracks["rough"]=new(.8,2);
        scene.Validate();
        sim.Reset(scene);
        Expect(.51f,.51f,.3f,.3f,"explicit base and track remain common without a signal");
    }

    private static void PowerGraph(string dir)
    {
        var scene = new Scene(1,[]) { Nodes=[
            new("million","scale","one",High:1e6),
            new("square","mul","million","million",Target:"world.fillPower"),
            new("tiny","scale","one",High:1e-12),
            new("out","mul","square","tiny",Target:"world.power"),
            new("minimum","min","one","cpu.load",Target:"world.rimPower")] };
        scene.World.Values["power"]=.35;
        var path = Path.Combine(dir,"power.screenscene");
        scene.Save(path);
        scene = Scene.Read(path);
        var sim = new Dynamics();
        sim.Reset(scene);
        sim.Step(scene.World,new Dictionary<string,double?> { ["cpu.load"]=double.PositiveInfinity },0);
        Check(sim.Environment["power"]==1 && sim.Environment["fillPower"]==3 && sim.Graph.Read("square")==1e12,
            $"world.power from 1e6 * 1e6 * 1e-12, got {sim.Environment["power"]}");
        Check(sim.Environment["rimPower"]==0 && sim.Graph.Read("minimum")==null,
            "non-finite second operand cannot be hidden by min");
        scene.Nodes=[new("overflow","mul","cpu.load","cpu.load",Target:"world.power")];
        sim.Reset(scene);
        sim.Step(scene.World,new Dictionary<string,double?> { ["cpu.load"]=double.MaxValue },0);
        Check(sim.Environment["power"]==.35 && sim.Graph.Read("overflow")==null,"overflow restores world base");
    }

    // A counter-clockwise triangle with reversed U and normals distinct from the face normal.
    private static byte[] TriangleAsset(bool uv=true, bool normals=true, string? channel=null,
        bool materials=false, bool reflected=false)
    {
        using var data = new MemoryStream();
        using var bin = new BinaryWriter(data);
        var views = new List<object>();
        var accessors = new List<object>();
        int Add(string type,int count,float[] values,float[]? min=null,float[]? max=null)
        {
            int index=views.Count;
            views.Add(new { buffer=0,byteOffset=data.Length,byteLength=4*values.Length });
            foreach (float v in values) bin.Write(v);
            var accessor = new Dictionary<string,object> {
                ["bufferView"]=index,["componentType"]=5126,["count"]=count,["type"]=type };
            if (min!=null && max!=null) { accessor["min"]=min; accessor["max"]=max; }
            accessors.Add(accessor);
            return index;
        }
        var attributes = new Dictionary<string,int> {
            ["POSITION"]=Add("VEC3",3,[0,0,0, 1,0,0, 0,1,0],[0,0,0],[1,1,0]) };
        if (uv) attributes["TEXCOORD_0"]=Add("VEC2",3,[1,1, 0,1, 1,0]);
        if (normals) attributes["NORMAL"]=Add("VEC3",3,[.6f,0,.8f, .6f,0,.8f, .6f,0,.8f]);
        var primitives = new List<object>();
        var root = new Dictionary<string,object> {
            ["asset"]=new {version="2.0"}, ["scene"]=0, ["scenes"]=new[]{new {nodes=new[]{0}}},
            ["nodes"]=new[]{new {mesh=0,scale=new[]{reflected ? -2 : 1,1,1}}},
            ["meshes"]=new[]{new {primitives}}, ["bufferViews"]=views, ["accessors"]=accessors };
        if (materials)
        {
            object Material(double metallicFactor,double roughnessFactor) =>
                new {pbrMetallicRoughness=new {metallicFactor,roughnessFactor}};
            root["materials"]=new[]{Material(.2,.3),Material(.8,.7)};
            for (int i=0;i<2;i++) primitives.Add(new {attributes,material=i});
        }
        else primitives.Add(new {attributes});
        if (channel!=null)
        {
            int input=Add("SCALAR",2,[0,2],[0],[2]);
            int output=channel switch
            {
                "scale" => Add("VEC3",2,[1,1,1, 3,1,1]),
                "rotation" => Add("VEC4",2,[0,0,0,1, 0,0,.70710677f,.70710677f]),
                _ => Add("VEC3",2,[0,0,0, 2,0,0])
            };
            root["animations"]=new[]{new {samplers=new[]{new {input,output}},
                channels=new[]{new {sampler=0,target=new {node=0,path=channel}}}}};
        }
        root["buffers"]=new[]{new {byteLength=data.Length}};
        var json=JsonSerializer.Serialize(root);
        var header=Encoding.UTF8.GetBytes(json.PadRight((json.Length+3)&~3));
        using var glb = new MemoryStream();
        using var writer = new BinaryWriter(glb);
        writer.Write(0x46546C67); writer.Write(2); writer.Write(28+header.Length+(int)data.Length);
        writer.Write(header.Length); writer.Write(0x4E4F534A); writer.Write(header);
        writer.Write((int)data.Length); writer.Write(0x004E4942); writer.Write(data.ToArray());
        return glb.ToArray();
    }
}
