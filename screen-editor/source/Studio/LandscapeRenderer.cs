using System.Numerics;
using JungleScreen.Scenes;
using Raylib_cs;

namespace JungleScreen;

// Only compiled resources can supply code or maps. Projects carry a preset ID and numeric inputs.
internal sealed class LandscapeRenderer : IDisposable
{
    private const string Vertex="""
        #version 330
        in vec3 vertexPosition;
        uniform mat4 mvp;
        out vec2 screenUV;
        void main(){
            gl_Position=mvp*vec4(vertexPosition,1.);
            screenUV=.5+.5*gl_Position.xy;
        }
        """;
    private const string Header="""
        #version 330
        in vec2 screenUV;
        out vec4 finalColor;
        uniform sampler2D texture0;
        uniform float sceneTime;
        uniform vec4 air;    // wind, wave amplitude, precipitation, water level
        uniform vec4 lamps;  // key, fill, rim, snow
        uniform vec3 sunPos; // XYZ of primary light
        vec3 landscape(vec2 uv);
        void main(){finalColor=vec4(clamp(landscape(screenUV),0.,1.),1.);}
        """;
    private readonly Shader program;
    private readonly Texture2D plate;
    private readonly int time,atmosphere,lights,sun,travel;
    private readonly int echoes;
    private Vector3 right, up;

    internal void SetView(Vector3 eye)
    {
        right=Vector3.Normalize(Vector3.Cross(Vector3.UnitY,eye));
        up=Vector3.Cross(eye,right);
    }

    // Positions are projected from the solved frame, including contacts and manual edits.
    internal void Project(Dynamics frame)
    {
        if (echoes<0) return;
        Span<Vector4> points=stackalloc Vector4[8];
        points.Clear();
        int i=0;
        foreach (var b in frame.Bodies)
        {
            if (b.Weight==0 || !b.Round || b.Part.Parent!=null) continue;
            Vector3 p=new((float)b.Position.X,(float)b.Position.Y,(float)b.Position.Z);
            points[i++]=new(Vector3.Dot(p,right),Vector3.Dot(p,up),(float)b.Radius,(float)b.Velocity.Y);
            if (i==points.Length) break;
        }
        Raylib.SetShaderValueV(program,echoes,points,ShaderUniformDataType.Vec4,points.Length);
    }

    internal LandscapeRenderer(string kind)
    {
        if (!Scenery.Kinds.ContainsKey(kind) || kind=="none") throw new InvalidDataException("Нет окружения.");
        var assembly=typeof(LandscapeRenderer).Assembly;
        using var source=assembly.GetManifestResourceStream("Cinema."+kind+".frag")
            ?? throw new InvalidDataException("Нет эффекта "+kind);
        using var file=new StreamReader(source);
        program=Raylib.LoadShaderFromMemory(Vertex,Header+"\n"+file.ReadToEnd());
        if (program.Id==0 || program.Id==Rlgl.GetShaderIdDefault())
            throw new InvalidOperationException("Ошибка шейдера окружения "+kind);
        try
        {
            time=Raylib.GetShaderLocation(program,"sceneTime");
            echoes=Raylib.GetShaderLocation(program,"echoes[0]");
            travel=kind=="fjord" ? Raylib.GetShaderLocation(program,"windTravel") : -1;
            atmosphere=Raylib.GetShaderLocation(program,"air");
            lights=Raylib.GetShaderLocation(program,"lamps");
            sun=Raylib.GetShaderLocation(program,"sunPos");
            using var image=assembly.GetManifestResourceStream("Cinema."+kind+".png");
            if (image==null) return;
            var bytes=new byte[image.Length];
            image.ReadExactly(bytes);
            var decoded=Raylib.LoadImageFromMemory(".png",bytes);
            try
            {
                if (decoded.Width<=0 || decoded.Height<=0) throw new InvalidDataException(kind);
                plate=Raylib.LoadTextureFromImage(decoded);
            }
            finally { Raylib.UnloadImage(decoded); }
            if (plate.Id==0) throw new InvalidOperationException("Текстура "+kind);
            Raylib.SetTextureFilter(plate,TextureFilter.Bilinear);
            Raylib.SetTextureWrap(plate,TextureWrap.Clamp);
        }
        catch { Dispose(); throw; }
    }

    internal void Draw(World w,double seconds,double windTravel,int width,int height)
    {
        if (time>=0) Raylib.SetShaderValue(program,time,(float)seconds,ShaderUniformDataType.Float);
        if (travel>=0) Raylib.SetShaderValue(program,travel,(float)windTravel,ShaderUniformDataType.Float);
        if (atmosphere>=0) Raylib.SetShaderValue(program,atmosphere,
            new Vector4((float)w["wind"],(float)w["waves"],(float)w["fall"],(float)w["water"]),ShaderUniformDataType.Vec4);
        if (lights>=0) Raylib.SetShaderValue(program,lights,
            new Vector4((float)w["power"],(float)w["fillPower"],(float)w["rimPower"],w.Snow?1:0),ShaderUniformDataType.Vec4);
        if (sun>=0) Raylib.SetShaderValue(program,sun,
            new Vector3((float)w["lightX"],(float)w["lightY"],(float)w["lightZ"]),ShaderUniformDataType.Vec3);
        Raylib.BeginShaderMode(program);
        try
        {
            if (plate.Id==0) Raylib.DrawRectangle(0,0,width,height,Color.White);
            else Raylib.DrawTexturePro(plate,new(0,0,plate.Width,plate.Height),new(0,0,width,height),Vector2.Zero,0,Color.White);
            Rlgl.DrawRenderBatchActive();
        }
        finally { Raylib.EndShaderMode(); }
    }

    public void Dispose()
    {
        if (plate.Id!=0) Raylib.UnloadTexture(plate);
        Raylib.UnloadShader(program);
    }
}
