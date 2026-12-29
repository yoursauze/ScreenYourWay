using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Runtime.InteropServices;
using SceneEngine.LiveScenes;

namespace JungleScreen.Scenes;

internal static partial class Checks
{
    internal static Scene RigScene(string? dir) => RigScene(dir,["Wave"]);

    private static Scene RigScene(string? dir,string[] clipNames)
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
            animations=clipNames.Select(name=>new {name,samplers=new[]{new {input=5,output=6}},
                channels=new[]{new {sampler=0,target=new {node=2,path="translation"}}}})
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

    // Exercise the real property buttons without showing a modal window on the desktop.
    private sealed class InspectorProbe(Scene scene) : StudioWindow(scene,(_,_,_)=>{},true,"Пульс")
    {
        internal readonly List<string?> Opened=[];
        protected override bool ConfirmDriver(NodeWindow dialog)
        {
            Opened.Add(dialog.SelectedForCheck);
            dialog.Close();
            return false;
        }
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
        var demo=new InspectorProbe(pulse);
        demo.MaterialPanel.IsExpanded=true;
        var cold=Snapshot(demo,dir,"pulse-low",1200,780,0);
        var hot=Snapshot(demo,dir,"pulse-high",1200,780,100);
        Check(!cold.SequenceEqual(hot) && demo.View.Value("sun","height")==1.42,"paused test signal changes textured geometry");
        Snapshot(demo,dir,"pulse-compact",910,540,50);
        demo.ReadingsPanel.ScrollToVerticalOffset(6);
        demo.MaterialPanel.IsExpanded=false;
        demo.Layout.UpdateLayout();
        var height=demo.Controls.Children.OfType<DockPanel>().SelectMany(row=>row.Children.OfType<Button>())
            .Single(button=>AutomationProperties.GetAutomationId(button)=="Value.height");
        height.BringIntoView();
        Snapshot(demo,dir,"pulse-gpu",910,540,100);
        Check(height.Focusable && height.IsTabStop && KeyboardNavigation.GetAcceptsReturn(height),
            "Pulse height supports Tab and Enter on a WPF button");
        Check(AutomationProperties.GetName(height).Contains("volume") && Equals(height.Content,1.42.ToString("0.##")),
            "Pulse height points to volume at full load");
        var hit=VisualTreeHelper.HitTest(demo.Layout,height.TranslatePoint(new Point(24,12),demo.Layout));
        Check(hit!=null && height.IsAncestorOf(hit.VisualHit),"Pulse height button receives pointer hits");
        height.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        using (var input=new HwndSource(new HwndSourceParameters("StudioCheck") { WindowStyle=0 }))
        {
            void KeyEvent(Key key,RoutedEvent action) =>
                height.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,input,Environment.TickCount,key) { RoutedEvent=action });
            KeyEvent(Key.Enter,Keyboard.KeyDownEvent);
            KeyEvent(Key.Enter,Keyboard.KeyUpEvent);
            KeyEvent(Key.Space,Keyboard.KeyDownEvent);
            KeyEvent(Key.Space,Keyboard.KeyUpEvent);
        }
        Check(demo.Opened.SequenceEqual(["volume","volume","volume"]) && !demo.Advanced.IsExpanded &&
            !demo.Undo.IsEnabled,"Click, Enter and Space open volume and cancel without an edit");
        var size=demo.Controls.Children.OfType<DockPanel>().SelectMany(row=>row.Children.OfType<Button>())
            .Single(button=>AutomationProperties.GetAutomationId(button)=="Value.size");
        size.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(demo.Opened.Count==3 && demo.Advanced.IsExpanded && (string)demo.Target.SelectedValue=="size",
            "a property without a driver opens sensor and track settings");
        void CheckGpuRows(params string[] keys)
        {
            var panel=demo.ReadingsPanel;
            foreach (string key in keys)
            {
                var line=demo.Readings.Children.OfType<Viewbox>().Select(box=>(TextBlock)box.Child)
                    .Single(text=>text.Text.StartsWith(Catalog.Signals[key].Title,StringComparison.Ordinal));
                var bounds=line.TransformToAncestor(panel).TransformBounds(new Rect(line.RenderSize));
                Check(bounds.Height>=12 && bounds.Width>0 && new Rect(panel.RenderSize).Contains(bounds),
                    $"compact complete row {key}");
            }
        }
        CheckGpuRows("gpu.load","gpu.temp");
        demo.ReadingsPanel.ScrollToBottom();
        demo.Layout.UpdateLayout();
        CheckGpuRows("gpu.fan","gpu.watts");
        StudioWindow.CheckInspectorHistory(Check);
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
        var twoClips=RigScene(null,["Wave","Second"]);
        StudioWindow.CheckClipReplacement(Check,twoClips,scene.Objects[0].Geometry!);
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
        NodeEditorTests(pulse,(name,frame)=>
        {
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using var output=File.Create(Path.Combine(dir,name+".png"));
            encoder.Save(output);
        });
        var window=new StudioWindow(copy,demo:true,sceneTitle:"Флаг");
        window.MaterialPanel.IsExpanded=true;
        Snapshot(window,dir,"cloth",1200,780,50);
        var floor=new Part("floor","box","floor","#FFFFFF"){Values=new(){["width"]=3,["height"]=.2}};
        var ball=new Part("ball","sphere","ball","#AAAAAA"){Body="free",Values=new(){["x"]=1.2,["y"]=2}};
        sim.Reset(new(1,[floor,ball]));
        for(int i=0;i<120;i++) sim.Step(new(),WindowsSignals.Simulate(50),1d/30);
        Check(Math.Abs(sim["ball"].Position.Y-.6)<.01,"narrow floor respects width and thickness");
    }

    private static void NodeEditorTests(Scene pulse,Action<string,BitmapSource> capture)
    {
        var initial=pulse.Nodes.ToArray();
        var graph=new NodeWindow(pulse,pulse.Nodes.Single(n=>n.Target=="sun.height"));
        var root=(FrameworkElement)graph.Content;
        static IEnumerable<FrameworkElement> Elements(FrameworkElement element)
        {
            yield return element;
            foreach (var child in LogicalTreeHelper.GetChildren(element).OfType<FrameworkElement>())
                foreach (var item in Elements(child)) yield return item;
        }
        T Find<T>(string id) where T:FrameworkElement => Elements(root).OfType<T>()
            .Single(item=>AutomationProperties.GetAutomationId(item)==id);
        void Click(string id)
        {
            var button=Find<Button>(id);
            Check(button.IsEnabled && AutomationProperties.GetName(button)!="","graph action "+id);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        void Frame(string name,int width,int height,string selected)
        {
            root.Measure(new Size(width,height));
            root.Arrange(new Rect(0,0,width,height));
            root.UpdateLayout();
            var frame=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            frame.Render(root);
            capture(name,frame);
            var card=Find<Button>("Card."+selected);
            var area=Find<ScrollViewer>("Board");
            var bounds=card.TransformToAncestor(area).TransformBounds(new Rect(card.RenderSize));
            Check(bounds.Left>=0 && bounds.Top>=0 && bounds.Right<=area.ViewportWidth && bounds.Bottom<=area.ViewportHeight,
                name+" selected node visible");
            foreach (string id in new[] { "Status","Result","Commit","Undo","Done" })
            {
                var part=Find<FrameworkElement>(id);
                var box=part.TransformToAncestor(root).TransformBounds(new Rect(part.RenderSize));
                Check(box.Width>0 && box.Height>0 && new Rect(root.RenderSize).Contains(box),name+" visible "+id);
            }
        }
        string Status() => Find<TextBlock>("Status").Text;
        string Reading(string id) => AutomationProperties.GetItemStatus(Find<Button>("Card."+id));
        Frame("graph",1170,715,"volume");
        Frame("graph-compact",800,480,"volume");
        var viewport=Find<ScrollViewer>("Board");
        var bar=(System.Windows.Controls.Primitives.ScrollBar)viewport.Template.FindName("PART_HorizontalScrollBar",viewport);
        Check(bar.ActualWidth>=viewport.ViewportWidth-1 && !bar.Track.IsDirectionReversed,"compact horizontal navigation");
        var route=Find<TextBlock>("Route").Text;
        Check(route.Contains("Загрузка CPU") && route.Contains("heat") && route.Contains("Ядро · CPU") &&
            route.Contains(Catalog.Properties["height"].Title),"Pulse readable route");
        Find<Slider>("Test").Value=100;
        Check(Reading("volume")==1.42.ToString("0.###"),"live graph reads full input");
        Find<Slider>("Test").Value=50;
        Find<Slider>("Time").Value=3.5;
        Check(Reading("cycle")=="1" && Reading("volume")==1.11.ToString("0.###"),"independent time and load");
        Find<Slider>("Time").Value=0;

        Click("Output.heat");
        Click("Output.heat");
        Check(!Find<Button>("Undo").IsEnabled && graph.Nodes.SequenceEqual(initial),"cancel pending connection");
        Click("Card.heat");
        Find<ComboBox>("InputA").SelectedValue="volume";
        Check(Status().Contains("Цикл") && graph.Nodes.SequenceEqual(initial),"cycle reported while editing input");
        Click("Undo");
        Check((string)Find<ComboBox>("InputA").SelectedValue=="cpu" && !Find<Button>("Undo").IsEnabled,
            "discard provisional input without a history step");
        Click("Branch.heat");
        Find<ComboBox>("Operation").SelectedValue="add";
        Find<ComboBox>("Destination").SelectedValue="sun";
        Find<ComboBox>("Property").SelectedValue="height";
        Click("Commit");
        Check(Status().Contains("volume") && graph.Nodes.SequenceEqual(initial),"duplicate target names owner and keeps graph");
        Find<ComboBox>("Property").SelectedValue="glow";
        Click("Commit");
        var branch=graph.Nodes.Last();
        Check(graph.Nodes.Length==initial.Length+1 && branch is { A:"heat", B:"one", Target:"sun.glow" },
            "new branch preserves source");
        viewport.ScrollToTop();
        root.UpdateLayout();
        Click("Output.heat");
        viewport.ScrollToBottom();
        root.UpdateLayout();
        Click("Input."+branch.Id+".B");
        Check(graph.Nodes.Last()==(branch with { B="heat" }) && Reading(branch.Id)=="1","replace B only");
        Frame("graph-binary",1170,715,branch.Id);
        Point End(string port) => ((PathGeometry)Find<System.Windows.Shapes.Path>("Wire."+branch.Id+"."+port).Data)
            .Figures.Single().Segments.OfType<BezierSegment>().Last().Point3;
        Check(End("A").Y<End("B").Y,"same source reaches two distinct input ports");
        var linked=graph.Nodes.ToArray();
        Click("Output."+branch.Id);
        viewport.ScrollToTop();
        root.UpdateLayout();
        Check(AutomationProperties.GetHelpText(Find<Button>("Input.heat.A")).Contains("цикл"),"cycle warning on destination");
        Click("Input.heat.A");
        Check(Status().Contains("Цикл") && graph.Nodes.SequenceEqual(linked),"cycle rejected atomically");
        Frame("graph-cycle",800,480,branch.Id);
        Click("Undo");
        Check(graph.Nodes.Last()==branch,"undo skips rejected link");
        Click("Redo");
        Check(graph.Nodes.SequenceEqual(linked),"redo restores both inputs");
        Click("Output.cpu");
        Click("Input."+branch.Id+".A");
        Check(graph.Nodes.Last()==(linked.Last() with { A="cpu" }),"replace A only");
        Click("Undo");
        Click("Undo");
        Click("Undo");
        Check(graph.Nodes.SequenceEqual(initial) && pulse.Nodes.SequenceEqual(initial),"undo branch, original untouched");

        graph.Select(initial[2]);
        Find<TextBox>("High").Text="NaN";
        Click("Commit");
        Check(Status().Contains("число") && graph.Nodes.SequenceEqual(initial),"invalid parameter keeps graph");
        Find<TextBox>("High").Text="1,8";
        Check(Find<TextBlock>("Result").Text.Contains(1.3.ToString("0.###")) && graph.Nodes.SequenceEqual(initial),
            "preview before commit with decimal comma");
        Click("Commit");
        var studio=new StudioWindow(pulse.Snapshot(),demo:true);
        studio.Test.Value=100;
        studio.ApplyNodes(graph.Nodes);
        Check(studio.View.Value("sun","height")==1.8,"studio applies graph");
        studio.UndoClick(studio,new());
        Check(studio.View.Value("sun","height")==1.42 && !studio.Undo.IsEnabled,"single studio undo restores Pulse");
        studio.ManualValue("rimPower");
        studio.Test.Value=0;
        Check(Math.Abs(studio.View.Environment["rimPower"]-2.7)<1e-6,"manual control preserves the displayed output");
        studio.UndoClick(studio,new());
        Check(Math.Abs(studio.View.Environment["rimPower"]-.2)<1e-6,"undo restores world driver and signal response");

        var branches=new Scene(1,[]) { Nodes=[new("n1","map","cpu.load",High:100),
            new("n2","add","n1","time"),new("n3","add","n2","cpu.load")] };
        graph=new NodeWindow(branches);
        graph.Select(branches.Nodes[2]);
        root=(FrameworkElement)graph.Content;
        Frame("graph-lanes",1300,715,"n3");
        Point Lane(string id) => ((PathGeometry)Find<System.Windows.Shapes.Path>("Wire."+id+".B").Data)
            .Figures.Single().Segments.OfType<LineSegment>().Single().Point;
        var second=Lane("n2");
        var third=Lane("n3");
        Check(Math.Abs(second.Y-third.Y)>=6 && Math.Min(second.Y,third.Y)>2 && second.X<third.X,
            "separate B lanes for time to n2 and cpu.load to n3");
        graph.Select(branches.Nodes[0]);
        var low=Find<TextBox>("Low");
        low.Text="100";
        Find<TextBox>("High").Text="0";
        Click("Done");
        Frame("graph-range",800,480,"n1");
        Check(ReferenceEquals(FocusManager.GetFocusedElement(graph),low),"Done focuses invalid minimum");
        FocusManager.SetFocusedElement(graph,Find<Button>("Done"));
        Click("Done");
        Check(Status().Contains("Минимум") && graph.Nodes.SequenceEqual(branches.Nodes) &&
            ReferenceEquals(FocusManager.GetFocusedElement(graph),low) &&
            AutomationProperties.GetLiveSetting(Find<TextBlock>("Status"))==AutomationLiveSetting.Polite &&
            graph.DialogResult==null && low.Text=="100" && Find<TextBox>("High").Text=="0",
            "repeated Done keeps draft and rejects reversed bounds");
        Check(graph.CheckEscape() && low.Text=="0" && Find<TextBox>("High").Text=="100" &&
            Find<Button>("Cancel").IsCancel,"Esc discards fields, ignores repeats and allows a new press to cancel");
        Click("Output.time");
        Check(graph.CheckEscape() && !Find<Button>("Undo").IsEnabled,"held Esc cancels only the wire");
    }
}

internal sealed partial class NodeWindow
{
    internal string? SelectedForCheck => selected;
    internal bool CheckEscape() => HandleEscape(false) && HandleEscape(true) && !HandleEscape(false);
}

internal partial class StudioWindow
{
    internal static void CheckClipReplacement(Action<bool,string> check,Scene doc,GeometryData single)
    {
        var editor=new StudioWindow(doc,demo:true);
        editor.Clips.SelectedIndex=1;
        var replacement=Glb.Parse(doc.Objects[0].Geometry!.Asset!.Bytes);
        editor.ReplaceGeometry(replacement);
        check(editor.active!.Clip==1 && editor.Clips.SelectedIndex==1 && ReferenceEquals(editor.active.Geometry,replacement),
            "GLB replacement keeps a compatible second clip");
        editor.ReplaceGeometry(single);
        check(editor.active.Clip==0 && editor.Clips.SelectedIndex==0,"missing replacement clip falls back to first");
        editor.UndoClick(editor,new());
        check(editor.active.Clip==1 && editor.Clips.SelectedIndex==1,"undo restores replacement clip and selection");
        editor.ReplaceGeometry(single with { Asset=null });
        check(editor.active.Clip==0 && editor.Clips.Visibility==Visibility.Collapsed,
            "replacement without clips hides animation selection");
    }

    internal static void CheckInspectorHistory(Action<bool,string> check)
    {
        var doc=new Scene(1,[new("ball","sphere","Шар","#FFFFFF")])
        {
            Landscape="fjord",
            Nodes=[new("wave","wave","time",Low:1,High:0,Target:"world.power")]
        };
        var studio=new StudioWindow(doc,demo:true);
        check(studio.Motion.IsChecked==SystemParameters.ClientAreaAnimation,"motion follows system on first open");
        studio.Motion.IsChecked=!SystemParameters.ClientAreaAnimation;
        studio.Accurate.IsChecked=false;
        studio.EnvironmentPanel.IsExpanded=false;
        studio.Target.SelectedValue="height";
        studio.Goal.Text="2";
        studio.Period.Text="3";
        studio.SetTrack(studio,new());
        check(studio.RemoveTrack.IsEnabled && studio.Shortcut(Key.Z,ModifierKeys.Control,studio.RemoveTrack),
            "Ctrl+Z after creating height track");
        check(studio.Accurate.IsChecked==false && !studio.EnvironmentPanel.IsExpanded &&
            studio.Motion.IsChecked!=SystemParameters.ClientAreaAnimation && !studio.RemoveTrack.IsEnabled,
            "undo keeps WPF, collapsed environment and explicit motion, disables removal");
        studio.Goal.Text="1,2";
        studio.Period.Text="7";
        studio.ClearTrack(studio,new());
        check(studio.Goal.Text=="1,2" && studio.Period.Text=="7" &&
            studio.Redo.IsEnabled && !studio.Undo.IsEnabled && !studio.dirty,"empty removal preserves fields and redo");
        check(!studio.Shortcut(Key.Y,ModifierKeys.Control,studio.Goal) &&
            studio.Shortcut(Key.Y,ModifierKeys.Control,studio.Redo) && studio.RemoveTrack.IsEnabled &&
            studio.active!.Tracks["height"].Seconds==3 && studio.Accurate.IsChecked==false &&
            !studio.EnvironmentPanel.IsExpanded && studio.Motion.IsChecked!=SystemParameters.ClientAreaAnimation,
            "Ctrl+Y outside text restores the track without resetting the view");
        studio.RemoveTrack.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        check(!studio.RemoveTrack.IsEnabled && !studio.active!.Tracks.ContainsKey("height"),
            "existing track can still be removed");

        var wave=new StudioWindow(doc.Snapshot(),demo:true);
        wave.Accurate.IsChecked=false;
        for (int i=0;i<5;i++) wave.View.Update(wave.scene,wave.sample,.1);
        double crest=wave.View.Environment["power"];
        wave.ManualValue("power");
        check(Math.Abs(crest-1)<1e-12 && wave.scene.World["power"]==crest && wave.scene.Nodes[0].Target=="",
            "WPF manual capture uses live 1 s wave after five 0.1 s steps");
        wave.UndoClick(wave,new());
        check(wave.scene.Nodes[0].Target=="world.power","undo restores wave driver");

        var feed=new StudioFeed();
        var paused=new StudioWindow(Scene.Read(Program.Pulse),demo:true) { Feed=feed };
        paused.Accurate.IsChecked=true;
        paused.EnvironmentPanel.IsExpanded=true;
        paused.Test.Value=0;
        paused.Camera.Value=24;
        paused.UndoClick(paused,new());
        paused.RedoClick(paused,new());
        check(paused.Accurate.IsChecked==true && paused.EnvironmentPanel.IsExpanded,
            "history preserves exact preview and expanded environment without landscape");
        feed.Set(new(paused.scene.Snapshot(),paused.sample,true));
        paused.timer.Start();
        paused.animation.Start();
        paused.display.Start();
        paused.WindowState=WindowState.Minimized;
        paused.UpdateWindowState();
        paused.Test.Value=100;
        paused.Changed(true);
        check(!paused.timer.IsEnabled && !paused.animation.IsEnabled && !paused.display.IsEnabled &&
            feed.Current==null && paused.rebuildView && paused.View.Value("sun","height")==.8,
            "minimizing stops display, sampling and animation and defers the rebuild");
        paused.WindowState=WindowState.Normal;
        paused.UpdateWindowState();
        check(!paused.rebuildView && paused.View.Value("sun","height")==1.42 && paused.Accurate.IsChecked==true,
            "restoring displays the latest signal and keeps exact mode");
    }

    internal static void CheckDraftFrames(Action<bool,string> check)
    {
        var editor=new StudioWindow(Scene.Read(Program.Pulse),demo:true);
        using (var renderer=new LiveSceneRenderer(Path.Combine(AppContext.BaseDirectory,"assets","live-scenes")))
        {
            CheckTimedFrame(check);
            // The renderer's ownership guard fails before a second GL context is opened.
            editor.EnsureStandalone();
            check(editor.standaloneThread!.Join(5000) && editor.startupError!=null,
                "3D · занятый контекст отклоняет автономный запуск");
        }
        try
        {
            var failed=editor.standaloneThread;
            editor.EnsureStandalone();
            var retry=editor.standaloneThread!;
            editor.EnsureStandalone();
            check(retry!=failed && retry==editor.standaloneThread && editor.startupError==null,
                "3D · повторный запуск после ошибки создаёт единственный поток");
            var feed=editor.standalone!;
            feed.Set(new(editor.scene.Snapshot(),editor.sample,false));
            var bitmap=new WriteableBitmap(960,480,96,96,PixelFormats.Bgr32,null);
            string? error=null;
            check(SpinWait.SpinUntil(()=>feed.TryRead(bitmap,out error) || error!=null ||
                Volatile.Read(ref editor.startupError)!=null,10000) && error==null && editor.startupError==null,
                "3D · автономный поток после перезапуска отдаёт кадр");
        }
        finally
        {
            editor.finished=true;
            check(editor.standaloneThread!.Join(5000),"3D · автономный поток завершён");
        }
    }

    private static void CheckTimedFrame(Action<bool,string> check)
    {
        var doc=new Scene(1,[new("ball","sphere","Шар","#FFFFFF")])
        {
            Nodes=[new("level","map","cpu.load",High:100),
                new("cycle","wave","time",Low:.4,High:0),
                new("strength","mul","cycle","level",Target:"world.power"),
                new("diameter","scale","strength",Low:1,High:2,Target:"ball.size")]
        };
        var feed=new StudioFeed();
        var window=new StudioWindow(doc,demo:true) { Feed=feed, submitted=doc.Snapshot(),
            screen=new WriteableBitmap(960,480,96,96,PixelFormats.Bgr32,null) };
        window.Accurate.IsChecked=window.Motion.IsChecked=true;
        window.Test.Value=75;
        using var worker=new StudioFeed.Worker(feed);
        var current=new StudioFeed.Request(window.submitted,WindowsSignals.Simulate(25),true,"ball");
        feed.Set(new(window.submitted,new StudioCheck.SampleOnRead(0,()=>feed.Set(current)),true,"ball"));
        worker.Tick(0);
        var buffer=new StudioFeed.Readout();
        bool Stale() => feed.TryRead(window.screen,out var failure) || failure!=null || feed.TryReadControls(ref buffer);
        check(ReferenceEquals(feed.Current,current) && !Stale(),"3D · смена сигнала внутри расчёта отбрасывает запоздавший кадр");
        worker.Tick(.02);
        feed.Set(current with { Sample=window.sample });
        check(!Stale(),"3D · новый запрос той же сцены отвергает старые пиксели и показания");
        static double Power(double t) => .75*(.5-.5*Math.Cos(Math.Tau*t/.4));
        worker.Tick(.04);
        bool first=feed.TryRead(window.screen,out var error);
        worker.Tick(.08);
        check(first && error==null && feed.TryReadControls(ref buffer) &&
            Math.Abs(buffer.WorldValues["power"]-Power(.04))<1e-12,
            "3D · готовность второго кадра не заменяет показания первого");
        window.nextReadout=long.MaxValue; // between two text refreshes
        window.ReadDisplay();
        var pixels=new byte[960*480*4];
        var reference=new byte[pixels.Length];
        window.screen.CopyPixels(pixels,960*4,0);
        using var expected=new GpuScene(doc);
        expected.Render(WindowsSignals.Simulate(75),.08,reference);
        var words=MemoryMarshal.Cast<byte,uint>(reference.AsSpan());
        JungleFramePixels.CopyBgrx(words,words);
        check(pixels.Zip(reference,(a,b)=>Math.Abs(a-b)).Max()<=1,"3D · пиксели OpenGL при 75% и 80 мс");
        double value=Power(.08);
        window.Sample(); // the one-second timer must leave the displayed GL frame intact
        bool shown=window.worldLabels["power"].Value.Text==value.ToString("0.##") &&
            Equals(window.numbers["size"].Content,(1+value).ToString("0.##"));
        window.ManualValue("power");
        check(shown && Math.Abs(doc.World["power"]-value)<1e-12 && doc.Nodes[2].Target=="",
            "3D · обновление сигнала сохраняет показания и точное ручное значение волны");
    }
}
