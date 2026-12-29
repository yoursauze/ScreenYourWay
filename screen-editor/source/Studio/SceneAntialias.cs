using System.Runtime.InteropServices;
using Raylib_cs;

namespace JungleScreen;

// One optional MSAA draw target per GpuScene. The single-sample raylib target
// remains the readback surface and can render the same frame on its own.
internal sealed unsafe class SceneAntialias : IDisposable
{
    private const uint Renderbuffer = 0x8D41, RenderbufferBinding = 0x8CA7;
    private const uint Rgba8 = 0x8058, Depth24 = 0x81A6, MaxSamples = 0x8D57;
    private const uint DrawFramebuffer = 0x8CA9, Multisample = 0x809D;
    private const int ColorBufferBit = 0x4000;

    // Load in the owning context. rlgl exposes framebuffer operations but no
    // multisample renderbuffer allocator. All these entry points are core in 3.3.
    private readonly delegate* unmanaged[Stdcall]<int, uint*, void> generate =
        (delegate* unmanaged[Stdcall]<int, uint*, void>)Proc("glGenRenderbuffers\0"u8);
    private readonly delegate* unmanaged[Stdcall]<uint, uint, void> bind =
        (delegate* unmanaged[Stdcall]<uint, uint, void>)Proc("glBindRenderbuffer\0"u8);
    private readonly delegate* unmanaged[Stdcall]<uint, int, uint, int, int, void> storage =
        (delegate* unmanaged[Stdcall]<uint, int, uint, int, int, void>)Proc("glRenderbufferStorageMultisample\0"u8);
    private readonly delegate* unmanaged[Stdcall]<int, uint*, void> deleteBuffers =
        (delegate* unmanaged[Stdcall]<int, uint*, void>)Proc("glDeleteRenderbuffers\0"u8);
    private readonly delegate* unmanaged[Stdcall]<int, uint*, void> deleteFramebuffers =
        (delegate* unmanaged[Stdcall]<int, uint*, void>)Proc("glDeleteFramebuffers\0"u8);

    private uint framebuffer, color, depth;

    private SceneAntialias() { }

    private static void* Proc(ReadOnlySpan<byte> name)
    {
        fixed (byte* p = name)
        {
            var address = Rlgl.GetProcAddress((sbyte*)p);
            return (nint)address is -1 or 1 or 2 or 3 ? null : address;
        }
    }

    internal static SceneAntialias? TryCreate(int width, int height)
    {
        glGetIntegerv(MaxSamples, out int limit);
        if (limit < 2 || glIsEnabled(Multisample) == 0) return null;
        glGetIntegerv(RenderbufferBinding, out int previous);
        for (int samples = 8; samples >= 2; samples /= 2)
        {
            if (samples > limit) continue;
            SceneAntialias target;
            try { target = new SceneAntialias(); }
            catch (EntryPointNotFoundException) { return null; }
            if (target.generate == null || target.bind == null || target.storage == null ||
                target.deleteBuffers == null || target.deleteFramebuffers == null) return null;

            bool ready = false;
            try
            {
                ready = target.Allocate(width, height, samples);
                if (ready) return target;
            }
            finally
            {
                target.bind(Renderbuffer, (uint)previous);
                Rlgl.DisableFramebuffer();
                if (!ready) target.Dispose();
            }
        }
        return null;
    }

    private bool Allocate(int width, int height, int samples)
    {
        framebuffer = Rlgl.LoadFramebuffer();
        if (glGetError() != 0 || framebuffer == 0) return false;
        uint* ids = stackalloc uint[2] { 0, 0 };
        generate(2, ids);
        color = ids[0];
        depth = ids[1];
        if (glGetError() != 0 || color == 0 || depth == 0) return false;
        bind(Renderbuffer, color);
        storage(Renderbuffer, samples, Rgba8, width, height);
        if (glGetError() != 0) return false;
        bind(Renderbuffer, depth);
        storage(Renderbuffer, samples, Depth24, width, height);
        if (glGetError() != 0) return false;
        const FramebufferAttachTextureType type = FramebufferAttachTextureType.Renderbuffer;
        Rlgl.FramebufferAttach(framebuffer, color, FramebufferAttachType.ColorChannel0, type, 0);
        Rlgl.FramebufferAttach(framebuffer, depth, FramebufferAttachType.Depth, type, 0);
        bool complete = Rlgl.FramebufferComplete(framebuffer);
        return glGetError() == 0 && complete;
    }

    internal void Bind() => Rlgl.EnableFramebuffer(framebuffer);

    internal bool Resolve(RenderTexture2D target)
    {
        int w = target.Texture.Width, h = target.Texture.Height;
        // Keep READ on the MSAA FBO. Equal rectangles preserve GL y=0 as row zero.
        try
        {
            Rlgl.BindFramebuffer(DrawFramebuffer, target.Id);
            Rlgl.BlitFramebuffer(0, 0, w, h, 0, 0, w, h, ColorBufferBit);
        }
        catch (EntryPointNotFoundException) { return false; }
        finally { Rlgl.EnableFramebuffer(target.Id); }
        uint error = glGetError();
        if (error == 0) return true;
        Raylib.TraceLog(TraceLogLevel.Warning, $"3D: GL error 0x{error:X} in multisample pass, retrying at 1x");
        return false;
    }

    public void Dispose()
    {
        // Own both attachments explicitly. rlUnloadFramebuffer also assumes
        // ownership of attached depth buffers on some versions of raylib.
        uint id = framebuffer;
        if (id != 0) deleteFramebuffers(1, &id);
        uint* ids = stackalloc uint[2] { color, depth };
        if (color != 0 || depth != 0) deleteBuffers(2, ids);
        framebuffer = color = depth = 0;
    }

    [DllImport("opengl32.dll", ExactSpelling = true)]
    private static extern void glGetIntegerv(uint name, out int value);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    private static extern byte glIsEnabled(uint name);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    private static extern uint glGetError();
}
