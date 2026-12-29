using System.Drawing;
using System.Drawing.Imaging;
using SceneEngine.LiveScenes;
using JungleScreen.Scenes;

namespace JungleScreen;

internal static partial class StudioCheck
{
    // Change state inside draft evaluation, without relying on thread scheduling.
    internal sealed class SampleOnRead(int load,Action change) : Dictionary<string,double?>(WindowsSignals.Simulate(load)),
        IReadOnlyDictionary<string,double?>
    {
        private Action? once=change;
        bool IReadOnlyDictionary<string,double?>.TryGetValue(string key,out double? value)
        {
            Interlocked.Exchange(ref once,null)?.Invoke();
            return TryGetValue(key,out value);
        }
    }

    private static void CheckEditorFeed(JungleController controller,string dir,Library.Entry? entry=null)
    {
        foreach (var size in new[]{new Size(480,1280),new Size(1920,480),new Size(480,480)})
        {
            var box=AdaptiveCanvas.FitRect(size,size.Width==size.Height);
            Check(box.Width==box.Height*2 && new Rectangle(Point.Empty,size).Contains(box) &&
                (size.Width!=size.Height || box.Width*box.Width+box.Height*box.Height <= size.Height*size.Height),
                "3D · полный кадр без обрезки "+size);
        }
        var feed=controller.Feed;
        var scene=Scene.Read(Scenes.Program.Pulse);
        var screen=new System.Windows.Media.Imaging.WriteableBitmap(960,480,96,96,System.Windows.Media.PixelFormats.Bgr32,null);
        byte[] Preview(int load,IReadOnlyDictionary<string,double?>? sample=null)
        {
            feed.Set(new(scene,sample??WindowsSignals.Simulate(load),false,"sun"));
            var timeout=System.Diagnostics.Stopwatch.StartNew();
            while(true)
            {
                if (feed.TryRead(screen,out string? error)) break;
                if (error!=null || timeout.Elapsed.TotalSeconds>10) throw new Exception(error ?? "Studio preview timeout");
                Thread.Sleep(10);
            }
            var readout=new StudioFeed.Readout();
            if (!feed.TryReadControls(ref readout) || readout.PartValues["height"]!=Scenes.Program.Evaluate(scene,["cpu.load="+load])["sun"]["height"])
                throw new Exception("Inspector and renderer disagree");
            var bytes=new byte[960*480*4];
            screen.CopyPixels(bytes,960*4,0);
            return bytes;
        }
        try
        {
            byte[] low=Preview(0), high=Preview(100);
            long frozen=0;
            int published=0;
            void Count() => Interlocked.Increment(ref published);
            try
            {
                var paused=Preview(25,new SampleOnRead(25,()=>
                {
                    controller.SetPreviewMinimized(true);
                    using var before=controller.CopyLatest(0,out frozen);
                    controller.Frames.Published+=Count;
                }));
                Preview(75); // the same worker must have finished the interrupted iteration
                using var changed=controller.CopyLatest(frozen,out long after);
                using var outputFrame=controller.OutputFrame(0,out _);
                Check(!paused.SequenceEqual(high) && outputFrame==null,"3D · черновик доступен при паузе основного вывода");
                Check(frozen>0 && changed==null && frozen==after && published==0,
                    "3D · пауза внутри черновика не меняет номер кадра и не вызывает публикацию");
            }
            finally { controller.Frames.Published-=Count; controller.SetPreviewMinimized(false); }
            Check(!low.SequenceEqual(high) && controller.Custom==null, "3D · черновик OpenGL реагирует без применения к выходу");
        }
        finally { feed.Set(null); }
        var startup=Scene.Read(entry?.Path??Scenes.Program.Startup);
        var editor=new StudioWindow(startup,(_,_,_)=>{},demo:true,sceneTitle:entry?.Title??Scenes.Program.StartupName);
        if (startup.Landscape!="none")
        {
            try
            {
                feed.Set(new(startup,WindowsSignals.Simulate(50),false));
                var timeout=System.Diagnostics.Stopwatch.StartNew();
                while (!feed.TryRead(screen,out string? error))
                {
                    if (error!=null || timeout.Elapsed.TotalSeconds>10) throw new Exception(error ?? "Landscape preview timeout");
                    Thread.Sleep(10);
                }
                editor.OutputImage.Source=screen;
                editor.OutputImage.Visibility=System.Windows.Visibility.Visible;
                editor.View.Visibility=editor.Rain.Visibility=System.Windows.Visibility.Hidden;
                SaveLayout(editor.Layout,1360,790,"landscape");
                SaveLayout(editor.Layout,910,540,"landscape-small");
            }
            finally { feed.Set(null); }
        }
        var library=new Library();
        var panel=(System.Windows.FrameworkElement)library.Content;
        SaveLayout(panel,962,586,"gallery");

        void SaveLayout(System.Windows.FrameworkElement element,int width,int height,string name)
        {
            element.Measure(new System.Windows.Size(width,height));
            element.Arrange(new System.Windows.Rect(0,0,width,height));
            element.UpdateLayout();
            var frame=new System.Windows.Media.Imaging.RenderTargetBitmap(width,height,96,96,System.Windows.Media.PixelFormats.Pbgra32);
            frame.Render(element);
            var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(frame));
            using var output=File.Create(Path.Combine(dir,name+".png"));
            png.Save(output);
        }
    }

    // Deterministic raw frames for visual comparisons. The shipping application does not invoke an encoder.
    internal static int EditorFrame(string folder)
    {
        Directory.CreateDirectory(folder);
        if (Directory.EnumerateFileSystemEntries(folder).Any()) return 2;
        JungleSceneService.CheckPausedCommit(Check);
        var entry=Environment.GetEnvironmentVariable("SCREENEDITOR_QA_LANDSCAPE") is string name
            ? Library.Catalog.Single(item=>item.File==name) : null;
        var controller=new JungleController(new SceneOptions());
        try { CheckEditorFeed(controller,folder,entry); }
        finally { controller.ShutdownAsync().GetAwaiter().GetResult(); }
        StudioWindow.CheckDraftFrames(Check);
        return 0;
    }

    internal static int Frames(string path,string raw)
    {
        if (!raw.EndsWith(".rgba",StringComparison.OrdinalIgnoreCase)) return 2;
        var scene=Scene.Read(path);
        using var renderer=new LiveSceneRenderer(Path.Combine(AppContext.BaseDirectory,"assets","live-scenes"));
        using var gpu=new GpuScene(scene);
        using var file=new FileStream(raw,FileMode.CreateNew,FileAccess.Write);
        byte[] pixels=new byte[960*480*4];
        for (int i=0;i<240;i++)
        {
            double load=50-45*Math.Cos(Math.Tau*i/240);
            gpu.Render(WindowsSignals.Simulate(load),i==0 ? 0 : 1d/30,pixels);
            file.Write(pixels);
        }
        return 0;
    }

    internal static int Cinema(string path,string folder)
    {
        Directory.CreateDirectory(folder);
        if (Directory.EnumerateFileSystemEntries(folder).Any()) throw new IOException("Ожидался пустой каталог.");
        var doc=Scene.Read(path);
        using var renderer=new LiveSceneRenderer(Path.Combine(AppContext.BaseDirectory,"assets","live-scenes"));
        var pixels=new byte[960*480*4];
        int Changes(byte[] first,byte[] last)
        {
            int count=0;
            for(int i=0;i<first.Length;i+=4)
                if (Math.Abs(first[i]-last[i])+Math.Abs(first[i+1]-last[i+1])+Math.Abs(first[i+2]-last[i+2])>9) count++;
            return count;
        }
        byte[] Frame(string name)
        {
            using var frame=JungleFramePixels.CopyBitmap(pixels,JungleSceneService.NativeSize);
            frame.Save(Path.Combine(folder,name+".png"),ImageFormat.Png);
            return (byte[])pixels.Clone();
        }
        using var gpu=new GpuScene(doc);
        var mid=WindowsSignals.Simulate(50);
        gpu.Render(mid,0,pixels);
        var start=Frame("start");
        using (var thumbnail=JungleFramePixels.CopyBitmap(pixels,JungleSceneService.NativeSize))
            thumbnail.Save(Path.Combine(folder,Path.GetFileNameWithoutExtension(path)+".jpg"),ImageFormat.Jpeg);
        gpu.Render(mid,0,pixels);
        // The GL multisample resolve can round a channel up or down by one LSB.
        int maxDelta=0;
        for(int i=0;i<start.Length;i++) maxDelta=Math.Max(maxDelta,Math.Abs(pixels[i]-start[i]));
        Console.WriteLine($"CINEMA still max channel delta={maxDelta}");
        if (maxDelta>1)
        {
            Frame("paused");
            throw new InvalidDataException("Пауза изменила кадр.");
        }
        for (int i=1;i<=90;i++)
        {
            gpu.Render(mid,1d/30,pixels);
            if(i==1 || i==30 || i==90) Frame("t"+i);
        }
        int movement=Changes(start,pixels);
        using var cold=new GpuScene(doc);
        cold.Render(WindowsSignals.Simulate(0),0,pixels);
        var low=Frame("cold");
        using var hot=new GpuScene(doc);
        hot.Render(WindowsSignals.Simulate(100),0,pixels);
        Frame("hot");
        int reaction=Changes(low,pixels);
        Console.WriteLine($"CINEMA motion={movement} signal={reaction} / 460800");
        var edit=doc.Snapshot();
        edit.Camera=12;
        edit.World.Values["gravity"]=3;
        foreach (var part in edit.Objects) part.Values["rough"]=.12;
        if (!gpu.TryEdit(doc,edit)) throw new InvalidDataException("Потеряны ресурсы предпросмотра.");
        gpu.Render(mid,0,pixels);
        var reused=(byte[])pixels.Clone();
        using var fresh=new GpuScene(edit);
        fresh.Render(mid,0,pixels);
        if (Changes(reused,pixels)!=0) throw new InvalidDataException("Черновик отличается от новой загрузки.");
        var replacement=edit.Snapshot();
        replacement.World.Ocean=!edit.World.Ocean;
        if (gpu.TryEdit(edit,replacement)) throw new InvalidDataException("Старая геометрия воды.");
        return movement>100 && reaction>100 ? 0 : 1;
    }
}

internal sealed partial class JungleSceneService
{
    internal static void CheckPausedCommit(Action<bool,string> check)
    {
        var owner=new JungleController(new StudioDocument { Work=new() },out var service);
        using var music=new StudioMusic(true);
        using var game=new StudioGame(true);
        var pixels=new byte[960*480*4];
        int notifications=0;
        service.Frames.Published+=()=>notifications++;
        void Publish(long epoch) => service.PublishFrame(pixels,default,null,false,owner.Layout,
            music,game,owner.Layout,owner.Options,epoch,showWidgets:false);
        try
        {
            long old=service.pauseEpoch;
            Publish(old);
            var first=service.latest;
            service.SetPaused(true);
            Publish(service.pauseEpoch);
            service.SetPaused(false);
            Publish(old);
            check(first!=null && first==service.latest && service.LastFrameNumber==1 && notifications==1,
                "3D · пауза и смена эпохи отбрасывают готовый кадр до публикации");
            Publish(service.pauseEpoch);
            check(service.LastFrameNumber==2 && notifications==2,"3D · первый свежий кадр после паузы");
        }
        finally
        {
            service.latest?.Dispose();
            service.spare?.Dispose();
            owner.ShutdownAsync().GetAwaiter().GetResult();
        }
    }
}
