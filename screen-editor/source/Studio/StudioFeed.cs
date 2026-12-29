using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using JungleScreen.Scenes;

namespace JungleScreen;

// The editor posts immutable drafts. Only the render thread owns the GL resources.
// Draft frames never enter the transport, export or live-panel queues.
internal sealed class StudioFeed
{
    internal sealed record Request(Scene Scene, IReadOnlyDictionary<string,double?> Sample, bool Animate, string? Selected=null);

    internal sealed class Readout
    {
        internal readonly Dictionary<string,double> WorldValues=new();
        internal readonly Dictionary<string,double> PartValues=new();
        internal string? Selected;

        internal void Capture(Dynamics frame,string? id)
        {
            foreach (var (key,value) in frame.Environment.Values) WorldValues[key]=value;
            Selected=id;
            PartValues.Clear();
            if (id!=null)
                foreach (var (key,value) in frame[id].Current) PartValues[key]=value;
        }
    }

    private Readout controls=new(), delivered=new();
    internal Request? Current;
    private readonly object gate=new();
    private Request? ready;
    private byte[]? frame;
    private string? failure;

    internal Action? Wake;
    internal void Set(Request? request)
    {
        lock (gate)
        {
            if (!ReferenceEquals(Current,request))
            {
                ready=null;
                delivered.WorldValues.Clear();
                Volatile.Write(ref Current,request);
            }
        }
        Wake?.Invoke();
    }

    internal bool TryRead(WriteableBitmap bitmap, out string? error)
    {
        lock (gate)
        {
            error=null;
            // A new signal, selection or motion state can reuse the same scene.
            if (ready==null || !ReferenceEquals(ready,Current)) return false;
            ready=null;
            error=failure;
            if (error!=null)
            {
                delivered.WorldValues.Clear();
                return false;
            }
            bitmap.WritePixels(new Int32Rect(0,0,960,480),frame!,960*4,0);
            // The producer can finish another frame before TryReadControls.
            (delivered,controls)=(controls,delivered);
            return true;
        }
    }

    internal bool TryReadControls(ref Readout buffer)
    {
        lock (gate)
        {
            if (delivered.WorldValues.Count==0) return false;
            (buffer,delivered)=(delivered,buffer);
            delivered.WorldValues.Clear();
            return true;
        }
    }

    internal sealed class Worker(StudioFeed feed) : IDisposable
    {
        private GpuScene? gpu;
        private byte[]? pixels;
        private Request? last;
        private double previous;
        public void Dispose()
        {
            gpu?.Dispose();
            gpu=null;
            last=null;
            pixels=null;
            lock(feed.gate)
            {
                feed.frame=null;
                feed.ready=null;
                feed.delivered.WorldValues.Clear();
            }
        }

        internal bool HasWork
        {
            get
            {
                var current=Volatile.Read(ref feed.Current);
                return !ReferenceEquals(current,last) || current?.Animate==true && gpu!=null;
            }
        }

        internal void Tick(double seconds)
        {
            var next=Volatile.Read(ref feed.Current);
            if (next==null)
            {
                if (last!=null) Dispose();
                return;
            }
            if (ReferenceEquals(last,next) && (!next.Animate || gpu==null)) return;
            bool rebuild=gpu==null || !ReferenceEquals(last?.Scene,next.Scene);
            try
            {
                if (rebuild && (gpu==null || last==null || !gpu.TryEdit(last.Scene,next.Scene)))
                {
                    gpu?.Dispose();
                    gpu=null;
                    gpu=new GpuScene(next.Scene);
                }
                pixels??=new byte[960*480*4];
                double dt=next.Animate && !rebuild && last?.Animate==true ? seconds-previous : 0;
                gpu!.Render(next.Sample,dt,pixels);
                lock (feed.gate)
                {
                    feed.frame??=new byte[pixels.Length];
                    JungleFramePixels.CopyBgrx(MemoryMarshal.Cast<byte,uint>(pixels.AsSpan()),
                        MemoryMarshal.Cast<byte,uint>(feed.frame.AsSpan()));
                    feed.controls.Capture(gpu.FrameValues,next.Selected);
                    feed.failure=null;
                    feed.ready=next;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                gpu?.Dispose();
                gpu=null;
                lock (feed.gate)
                {
                    feed.failure=ex.GetBaseException().Message;
                    feed.ready=next;
                }
            }
            last=next;
            previous=seconds;
        }
    }
}

internal sealed partial class JungleSceneService
{
    internal readonly StudioFeed Feed=new();
}

internal sealed partial class JungleController
{
    internal StudioFeed Feed => scene.Feed;
}
