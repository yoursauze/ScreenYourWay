using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace JungleScreen.Scenes;

internal static partial class Checks
{
    internal static Scene RigScene(string? dir)
    {

        using var buffer=new MemoryStream();
        using var bin=new BinaryWriter(buffer);
        var views=new List<object>();
        void Add(byte[] bytes)
        {
            while(buffer.Length%4!=0) bin.Write((byte)0);
            views.Add(new {buffer=0,byteOffset=buffer.Length,byteLength=bytes.Length});
            bin.Write(bytes);
        }
        void Floats(params float[] values) => Add(values.SelectMany(BitConverter.GetBytes).ToArray());
        Floats(-1,-1,0, 1,-1,0, 1,1,0, -1,1,0);
        Floats(0,1,1,1,1,0,0,0);
        Add([0,0,0,0, 0,0,0,0, 1,0,0,0, 1,0,0,0]);
        Floats(1,0,0,0, 1,0,0,0, 1,0,0,0, 1,0,0,0);
        Add([0,1,2,0,2,3]);
        Floats(0,1,2);
        Floats(0,0,0, 1,0,0, 0,0,0);
        Floats(1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1, 1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1);
        var image=new PngBitmapEncoder();
        byte[] pixels=[0,0,255,255,0,255,0,255,255,0,0,255,255,255,255,255];
        image.Frames.Add(BitmapFrame.Create(BitmapSource.Create(2,2,96,96,PixelFormats.Bgra32,null,pixels,8)));
        using var png=new MemoryStream();
        image.Save(png);
        Add(png.ToArray());
        while(buffer.Length%4!=0) bin.Write((byte)0);
        var json=JsonSerializer.Serialize(new
        {
            asset=new {version="2.0"},scene=0,scenes=new[]{new {nodes=new[]{0,1}}},
            nodes=new object[]{new {mesh=0,skin=0},new {children=new[]{2}},new {name="tip"}},
            buffers=new[]{new {byteLength=buffer.Length}},bufferViews=views,
            accessors=new object[]{
                new {bufferView=0,componentType=5126,count=4,type="VEC3",min=new[]{-1,-1,0},max=new[]{1,1,0}},
                new {bufferView=1,componentType=5126,count=4,type="VEC2"},
                new {bufferView=2,componentType=5121,count=4,type="VEC4"},
                new {bufferView=3,componentType=5126,count=4,type="VEC4"},
                new {bufferView=4,componentType=5121,count=6,type="SCALAR"},
                new {bufferView=5,componentType=5126,count=3,type="SCALAR",min=new[]{0},max=new[]{2}},
                new {bufferView=6,componentType=5126,count=3,type="VEC3"},
                new {bufferView=7,componentType=5126,count=2,type="MAT4"}},
            images=new[]{new {bufferView=8,mimeType="image/png"}}, textures=new[]{new {source=0}},
            materials=new[]{new {pbrMetallicRoughness=new {baseColorTexture=new {index=0},metallicFactor=.25,roughnessFactor=.65}}},
            meshes=new[]{new { primitives=new[]{new {attributes=new {POSITION=0,TEXCOORD_0=1,JOINTS_0=2,WEIGHTS_0=3},indices=4,material=0}}}},
            skins=new[]{new {joints=new[]{1,2},skeleton=1,inverseBindMatrices=7}},
            animations=new[]{new {name="Wave",samplers=new[]{new {input=5,output=6}},channels=new[]{new {sampler=0,target=new {node=2,path="translation"}}}}}
        });
        var header=Encoding.UTF8.GetBytes(json.PadRight((json.Length+3)&~3));
        using var glb=new MemoryStream();
        using(var writer=new BinaryWriter(glb,Encoding.UTF8,true))
        {
            writer.Write(0x46546C67); writer.Write(2); writer.Write(28+header.Length+(int)buffer.Length);
            writer.Write(header.Length); writer.Write(0x4E4F534A); writer.Write(header);
            writer.Write((int)buffer.Length); writer.Write(0x004E4942); writer.Write(buffer.ToArray());
        }
        var bytes=glb.ToArray();
        if (dir!=null) File.WriteAllBytes(Path.Combine(dir,"flag.glb"),bytes);
        return new Scene(1,[new("flag","mesh","Флаг","#FFFFFF")
            { Geometry=Glb.Parse(bytes),Values=new(){["size"]=2.8} }])
        {
            Nodes=[new("level","map","cpu.load",High:100),
                new("energy","scale","level",Low:0,High:2,Target:"world.fillPower"),
                new("scale","scale","level",Low:.5,High:1.5,Target:"flag.width"),
                new("metal","scale","level",Target:"flag.metal"),
                new("shift","scale","level",Low:-.1,High:.1,Target:"flag.u"),
                new("rate","scale","level",Low:0,High:2,Target:"flag.speed")]
        };
    }

    private static void GraphTests(string dir)
    {
        // The old single-part check loses the parent, even for an otherwise valid binding.
        var family=Scene.Read(Program.Tide);
        var cap=family.Objects.Single(p=>p.Id=="cap");
        var alone=cap with { Links=new() { ["metal"]=new("cpu.load",0,100,0,1) } };
        Reject(new Scene(1,[alone]).Validate);
        var editor=new StudioWindow(family,demo:true);
        editor.Parts.SelectedItem=cap;
        editor.Target.SelectedValue="metal";
        editor.ApplyLink(editor,new());
        Check(cap.Parent=="buoy" && cap.Links["metal"]==alone.Links["metal"] && editor.Message.Text=="",
            "sensor binding keeps parent in context");
        editor.UndoClick(editor,new());
        Check(((Part)editor.Parts.SelectedItem).Parent=="buoy" && !((Part)editor.Parts.SelectedItem).Links.ContainsKey("metal"),
            "undo binding preserves parent");
        var pulse=Scene.Read(Program.Pulse);
        Check(Program.Evaluate(pulse,["cpu.load=100"])["sun"]["height"]==1.42,"evaluate graph from CLI");
        var demo=new StudioWindow(pulse,(_,_,_)=>{},true,"Пульс");
        demo.MaterialPanel.IsExpanded=true;
        var cold=Snapshot(demo,dir,"pulse-low",1200,780,0);
        var hot=Snapshot(demo,dir,"pulse-high",1200,780,100);
        Check(!cold.SequenceEqual(hot) && demo.View.Value("sun","height")==1.42,"paused test signal changes textured geometry");
        Snapshot(demo,dir,"pulse-compact",910,540,50);
        var signal=WindowsSignals.Simulate(50);
        var draft=new Scene(1,[]) {Nodes=[new("gain","map","cpu.load",High:100,Target:"world.power")]};
        Check(!Dynamics.Moving(draft,signal),"static graph skips animation");
        var math=new Patch(new Scene(1,[]) {Nodes=[new("i","invert","one"),new("m","max","i","one"),
            new("s","add","i","m"),new("h","min","s","one"),new("w","wave","time",Low:4),
            new("out","mul","w","h"),new("gate","switch","out",Low:.75,High:2),new("avg","smooth","gate",Low:1)]});
        math.Update(signal,0,0);
        math.Update(signal,2,.1);
        Check(math.Read("out")==1 && math.Read("avg") is >0 and <1,"math, wave, threshold and smoothing");
        var scene=RigScene(dir);
        string file=Path.Combine(dir,"rig.screenscene");
        scene.Save(file);
        var copy=Scene.Read(file);
        var part=copy.Objects.Single();
        Reject((copy with { Objects=[part with {Clip=2}] }).Validate);
        Reject((copy with { Objects=[part with {Texture=[1,2,3]}] }).Validate);
        Reject((copy with { Nodes=Enumerable.Range(0,65).Select(i=>new PatchNode("n"+i,"invert","one")).ToArray() }).Validate);
        var asset=part.Geometry!.Asset!;
        var external=asset.Bytes.ToArray();
        int at=external.AsSpan().IndexOf("\"name\":\"Wave\""u8);
        Check(at>=0,"test fixture has a clip label");
        "\"uri\":\"x.png\""u8.CopyTo(external.AsSpan(at));
        Reject(()=>Glb.Parse(external));
        var surface=asset.Surfaces.Single();
        Check(asset.Clips.Length==1 && surface.ColorMap!=null && surface.Metal==.25f && surface.Rough==.65f,"rig and material reload");
        var item=Drawable.Split(part).Single();
        item.Advance(0);
        float start=item.Points[2].X;
        item.Advance(1);
        Check(item.Points[2].X-start>.49 && item.Points[0].X==-.5f,"joint moves weighted vertices only");
        var export=Path.Combine(dir,"reexport.glb");
        ModelWriter.Write(part,export);
        Check(File.ReadAllBytes(export).SequenceEqual(asset.Bytes),"preserve imported GLB");
        var sim=new Dynamics();
        sim.Reset(copy);
        sim.Step(copy.World,WindowsSignals.Simulate(75),.1);
        Check(sim.Environment["fillPower"]==1.5 && sim["flag"]["width"]==1.25 && sim["flag"]["metal"]==.75 &&
            Math.Abs(sim["flag"]["u"]-.05)<1e-6 && sim["flag"]["speed"]==1.5,"graph fan-out");
        sim.Step(copy.World,new Dictionary<string,double?>(),.1);
        Check(sim["flag"]["width"]==1 && sim.Environment["fillPower"]==0,"missing input falls back");
        Reject((copy with {Nodes=[new("a","add","b","one"),new("b","invert","a")]}).Validate);
        Reject((copy with {Nodes=[new("a","scale","one",Target:"missing.metal")]}).Validate);
        Reject((copy with {Nodes=[.. copy.Nodes,new("a","scale","one",Target:"flag.width")]}).Validate);
        var graph=new NodeWindow(copy);
        graph.Select(copy.Nodes[0]);
        graph.Commit(true);
        Check(graph.Nodes.Length==6,"reject dangling wire");
        graph.Select(null);
        graph.Commit(false);
        Check(graph.Nodes.Length==7 && copy.Nodes.Length==6,"graph isolated draft");
        graph=new NodeWindow(pulse);
        graph.Select(pulse.Nodes[2]);
        var root=(FrameworkElement)graph.Content;
        root.Measure(new Size(1170,715)); root.Arrange(new Rect(0,0,1170,715)); root.UpdateLayout();
        var frame=new RenderTargetBitmap(1170,715,96,96,PixelFormats.Pbgra32);
        frame.Render(root);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(frame));
        using(var output=File.Create(Path.Combine(dir,"graph.png"))) encoder.Save(output);
        var window=new StudioWindow(copy,demo:true,sceneTitle:"Флаг");
        window.MaterialPanel.IsExpanded=true;
        Snapshot(window,dir,"cloth",1200,780,50);
        var floor=new Part("floor","box","floor","#FFFFFF"){Values=new(){["width"]=3,["height"]=.2}};
        var ball=new Part("ball","sphere","ball","#AAAAAA"){Body="free",Values=new(){["x"]=1.2,["y"]=2}};
        sim.Reset(new(1,[floor,ball]));
        for(int i=0;i<120;i++) sim.Step(new(),WindowsSignals.Simulate(50),1d/30);
        Check(Math.Abs(sim["ball"].Position.Y-.6)<.01,"narrow floor respects width and thickness");
    }
}
