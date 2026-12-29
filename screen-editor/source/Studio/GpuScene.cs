using System.Numerics;
using MeshGeometry3D = System.Windows.Media.Media3D.MeshGeometry3D;
using JungleScreen.Scenes;
using Raylib_cs;
using SceneEngine.LiveScenes;
using GpuMesh = Raylib_cs.Mesh;

namespace JungleScreen;

// Reuse the hidden context, depth buffer and RGBA readback convention of the panel renderer.
internal sealed partial class GpuScene : IDisposable
{
    private const int Width = 960, Height = 480;
    private const string Vertex = """
        #version 330
        in vec3 vertexPosition;
        in vec2 vertexTexCoord;
        out vec2 tex;
        in vec3 vertexNormal;
        uniform vec4 rowX, rowY, rowZ;
        uniform vec3 eye;
        centroid out vec3 normal;
        out vec3 position;
        out float above;
        uniform vec4 ocean, shoreline;
        float surface(vec2 p, vec3 wave) {
            float x=p.x, z=p.y, t=wave.z;
            return wave.x + wave.y*(.32*sin(2.4*x+1.1*z-2.*t)+.17*sin(3.3*z-x+2.5*t)+.07*sin(6.*x+4.*z-4.*t));
        }
        void main() {
            tex=vertexTexCoord;
            mat3 basis = transpose(mat3(rowX.xyz, rowY.xyz, rowZ.xyz));
            vec3 p = basis * vertexPosition + vec3(rowX.w, rowY.w, rowZ.w);
            if (ocean.w > .5) p.y=surface(p.xz,ocean.xyz);
            position=p;
            vec3 right = normalize(cross(vec3(0,1,0), eye));
            vec3 up = cross(eye, right);
            // Reflect and clip using the same signed distance on each triangle.
            // The real and mirrored surfaces then meet along the zero contour.
            above=0.;
            if (shoreline.w!=0.) {
                above=p.y-surface(p.xz,shoreline.xyz);
                if (shoreline.w<0.) {
                    p.y-=2.*above;
                    p+=right*.018*smoothstep(0.,.24,above)*sin(p.y*103.+shoreline.z*2.7+rowX.w);
                }
            }
            gl_Position = vec4(dot(p,right)/5.2, -dot(p,up)/2.6, -dot(p,eye)/24., 1.);
            normal = transpose(inverse(basis)) * vertexNormal;
            if (ocean.w > .5) normal=vec3(p.y-surface(p.xz+vec2(.02,0),ocean.xyz),.02,p.y-surface(p.xz+vec2(0,.02),ocean.xyz));
        }
        """;
    private const string Fragment = """
        #version 330
        centroid in vec3 normal;
        in vec3 position;
        in float above;
        in vec2 tex;
        uniform vec4 lamp, ocean, shoreline, fillLight, edgeLight, uv, pbr, emission, mapFlags;
        uniform sampler2D baseMap, packedMap, normalMap, emissionMap;
        uniform vec3 eye;
        uniform vec4 paint;
        uniform float studioFinish;
        uniform vec4 casters[8];
        out vec4 finalColor;
        // A rotated grid within one pixel. Use regular (non-centroid) UV
        // derivatives so the mip level stays stable across shared edges.
        vec4 filterAlbedo(vec2 st) {
            vec2 dx = dFdx(st), dy = dFdy(st);
            vec2 a = (dx + 3.*dy)*.125, b = (3.*dx - dy)*.125;
            dx *= .5; dy *= .5;
            return .25*(textureGrad(baseMap, st-a, dx, dy) + textureGrad(baseMap, st+a, dx, dy)
                      + textureGrad(baseMap, st-b, dx, dy) + textureGrad(baseMap, st+b, dx, dy));
        }
        vec3 illuminate(vec4 source, vec3 tint, vec3 n, vec3 base, float metal, float rough) {
            vec3 d=source.xyz-position;
            vec3 l=d/max(.0001,length(d));
            vec3 h=normalize(l+eye+vec3(1e-6));
            float nl=max(dot(n,l),0.), nv=max(dot(n,eye),.001);
            float a2=pow(max(rough,.09),4.);
            float k=(rough+1.)*(rough+1.)*.125;
            float D=a2/(3.141593*pow(max(dot(n,h),0.)*max(dot(n,h),0.)*(a2-1.)+1.,2.));
            vec3 f0=mix(vec3(.04),base,metal);
            vec3 F=f0+(1.-f0)*pow(1.-clamp(dot(h,eye),0.,1.),5.);
            vec3 spec=D*F/max(4.*(nl*(1.-k)+k)*(nv*(1.-k)+k),.001);
            return tint*source.w*nl*((1.-F)*base*(1.-metal)+spec)/(.55+.02*dot(d,d));
        }
        void main() {
            vec3 n = normalize(normal);
            if (dot(n,eye) < 0.) n = -n;
            vec3 d = lamp.xyz-position;
            vec3 key = d/max(.001,length(d));
            float energy = lamp.w/(.55+.01*dot(d,d));
            vec3 rim = normalize(vec3(4,-1,-2));
            vec3 light = vec3(.2,.22,.29) + energy*max(dot(n,key),0.) +
                vec3(.52,.54,1.)*max(dot(n,rim),0.);
            float shine = energy*pow(max(dot(n,normalize(key+eye)),0.),45.) +
                .6*pow(max(dot(n,normalize(rim+eye)),0.),45.);
            vec3 rgb = paint.rgb*(light+paint.a) + shine*vec3(.71,.84,.92);
            if(ocean.w>.5) {
                vec2 uv=position.xz;
                vec2 swell=vec2(sin(uv.y*13.+uv.x*9.-ocean.z*3.),cos(uv.x*18.-uv.y*11.+ocean.z*4.));
                vec2 ripple=vec2(cos(uv.x*36.+uv.y*13.+swell.x),sin(uv.y*30.-uv.x*7.+swell.y));
                n=normalize(n+vec3(swell.x*.13+ripple.x*.055,0.,swell.y*.13+ripple.y*.055)*ocean.y);
                shine=energy*pow(max(dot(n,normalize(key+eye)),0.),90.);
                float fresnel=pow(1.-clamp(dot(n,eye),0.,1.),3.);
                float crest=smoothstep(.22,.48,position.y-ocean.x);
                float fleck=sin(position.x*85.+sin(position.z*40.))+cos(position.z*73.);
                rgb=mix(vec3(.015,.09,.19),vec3(.035,.57,.65),.25+.3*n.y-.45*dot(n,eye));
                rgb=rgb*light+vec3(.27,.46,.59)*fresnel+vec3(.8,.96,1.)*shine;
                rgb=mix(rgb,vec3(.8,1.,1.),crest*(.55+.18*fleck));
                rgb=mix(rgb,vec3(.09,.14,.21),smoothstep(3.,10.,-dot(position,eye)));
            }
            else {
                vec2 st=tex*uv.x+uv.yz;
                vec4 albedo=mapFlags.x>.5 ? filterAlbedo(st) : vec4(1.);
                if (albedo.a*pbr.z<.4) discard;
                vec3 base=paint.rgb*mix(vec3(1.),albedo.rgb,uv.w);
                vec3 mr=mapFlags.y>.5 ? texture(packedMap,st).rgb : vec3(1.);
                float metal=pbr.x*mr.b, rough=clamp(pbr.y*mr.g,.04,1.);
                if (mapFlags.z>.5) {
                    vec3 a=dFdx(position), b=dFdy(position);
                    vec2 u=dFdx(st), v=dFdy(st);
                    float det=u.x*v.y-v.x*u.y;
                    if(abs(det)>1e-10) {
                        vec3 T=normalize((a*v.y-b*u.y)/det);
                        vec3 B=normalize((b*u.x-a*v.x)/det);
                        n=normalize(mat3(T,B,n)*(texture(normalMap,st).xyz*2.-1.));
                    }
                }
                vec3 glow=emission.rgb*(mapFlags.w>.5 ? texture(emissionMap,st).rgb : vec3(1.));
                rgb=base*(vec3(.21,.23,.29)+paint.a)+glow;
                rgb+=illuminate(lamp,vec3(1.),n,base,metal,rough);
                rgb+=illuminate(fillLight,vec3(.32,.65,1.),n,base,metal,rough);
                rgb+=illuminate(edgeLight,vec3(1.,.48,.16),n,base,metal,rough);
                rgb+=mix(vec3(.15,.16,.28),base,metal)*pow(1.-max(0.,dot(n,eye)),3.);
                if (studioFinish>0.) {
                    // Softboxes reflected by polished metal. Rougher surfaces blur the strips.
                    vec3 r=reflect(-eye,n);
                    float blur=.014+.36*rough*rough;
                    float upper=smoothstep(.57-blur,.57+blur,r.y)*(1.-smoothstep(.85-blur,.85+blur,r.y));
                    float side=1.-smoothstep(.045,.065+blur,abs(r.x+.79));
                    float horizon=1.-smoothstep(.012,.036+blur,abs(r.y+.19));
                    float edge=pow(1.-clamp(dot(n,eye),0.,1.),3.);
                    vec3 env=vec3(.04,.065,.09)+vec3(1.,.94,.83)*upper*(.6-.4*r.x)
                        +vec3(.4,.55,.72)*pow(abs(r.x),8.)*.68
                        +vec3(.45,.82,1.)*side*max(0.,r.y+.6)+vec3(1.,.4,.16)*horizon;
                    float exposure=clamp(.65*lamp.w+.3*(fillLight.w+edgeLight.w),0.,1.);
                    rgb=rgb*(1.-.32*metal)+env*exposure*(.09+metal+.3*edge)
                        *mix(vec3(1.),base,metal*.72)*(1.-.78*rough);
                    rgb=rgb/(.97+.19*rgb);
                    rgb*=.86+.14*smoothstep(-1.7,-.85,position.y);
                    // Ambient contact under the free bodies, including on tilted supports.
                    if(pbr.w==0.) {
                        for(int i=0;i<8;i++) {
                            vec4 ball=casters[i];
                            if(ball.w<=0.) break;
                            vec3 v=(ball.xyz-position)/ball.w;
                            float h=max(0.,dot(v,n));
                            vec3 lateral=v-h*n;
                            float shadow=exp(-2.2*dot(lateral,lateral)-1.4*max(h-1.,0.));
                            rgb*=1.-.77*shadow*smoothstep(.15,.83,h);
                        }
                    }
                }
            }
            if (shoreline.w!=0.) {
                if (above<0.) discard;
                if (shoreline.w<0.) {
                    float d=gl_FragCoord.y, t=shoreline.z;
                    float streak=.5+.3*sin(d*1.61+t*4.)+.2*sin(d*.72-t*1.8);
                    finalColor=vec4(rgb*vec3(.62,.73,.85),(.3+.56*streak)*exp(-above*1.7));
                    return;
                }
            }
            finalColor=vec4(rgb,1.);
        }
        """;


    private readonly Dynamics simulation = new();
    internal Dynamics FrameValues => simulation;
    private World sourceWorld;
    private readonly int ocean, shoreline;
    private readonly int casters=-1;
    private readonly bool lake, drawWeather;
    private readonly GpuMesh water;
    private readonly RenderTexture2D target;
    private readonly LandscapeRenderer? background;
    private double windTravel;
    private SceneAntialias? antialias;
    private readonly Material original;
    private readonly Shader shader;
    private readonly int rowX, rowY, rowZ, paint;
    private bool disposed;

    internal GpuScene(Scene scene)
    {
        sourceWorld = scene.World;
        lake = (scene.Landscape is "fjord" or "moon") && sourceWorld.Ocean;
        drawWeather = scene.Landscape is "none" or "club" or "balance" or "moon";
        simulation.Reset(scene);
        try
        {
            target = Raylib.LoadRenderTexture(Width, Height);
            if (target.Id == 0 || target.Texture.Id == 0 || target.Depth.Id == 0 || !Rlgl.FramebufferComplete(target.Id))
                throw new InvalidOperationException("3D framebuffer");
            if (scene.Landscape!="none") background=new LandscapeRenderer(scene.Landscape);
            if (scene.Objects.Count!=0 || sourceWorld.Ocean) antialias = SceneAntialias.TryCreate(Width, Height);
            shader = Raylib.LoadShaderFromMemory(Vertex, Fragment);
            if (shader.Id == 0 || shader.Id == Rlgl.GetShaderIdDefault()) throw new InvalidOperationException("3D shader");
            original = Raylib.LoadMaterialDefault();
            rowX = Uniform("rowX");
            rowY = Uniform("rowY");
            rowZ = Uniform("rowZ");
            paint = Uniform("paint");
            if (scene.Landscape is "club" or "balance")
            {
                Raylib.SetShaderValue(shader,Uniform("studioFinish"),1f,ShaderUniformDataType.Float);
                casters=Uniform("casters[0]");
            }
            ocean = Uniform("ocean");
            shoreline = Uniform("shoreline");
            InitMaps();
            if (sourceWorld.Ocean && !lake) water = Upload(Ocean.Grid(160, 128));
            SetCamera(scene.Camera);
            foreach (var part in scene.Objects)
            foreach (var item in Drawable.Split(part))
                objects.Add((item, Upload(item.Geometry,item.Animated), item.Tint));
        }
        catch { Dispose(); throw; }
    }

    private void SetCamera(double angle)
    {
        var (sin, cos) = MathF.SinCos((float)angle * MathF.PI / 180);
        var eye=Vector3.Normalize(new Vector3(sin, .32f, cos));
        background?.SetView(eye);
        Raylib.SetShaderValue(shader, Uniform("eye"), eye, ShaderUniformDataType.Vec3);
    }

    // Called on the GL thread for immutable snapshots. Reuse the framebuffer, shaders and
    // vertex buffers while dragging a slider. A change to a baked attribute requires upload.
    internal bool TryEdit(Scene previous, Scene next)
    {
        if (previous.Landscape!=next.Landscape || previous.World.Ocean!=next.World.Ocean ||
            previous.Objects.Count!=next.Objects.Count) return false;
        bool recolor=false;
        for (int i=0;i<next.Objects.Count;i++)
        {
            var a=previous.Objects[i];
            var b=next.Objects[i];
            if (a.Id!=b.Id || a.Shape!=b.Shape || a.Clip!=b.Clip ||
                !ReferenceEquals(a.Geometry,b.Geometry) || !ReferenceEquals(a.Texture,b.Texture)) return false;
            recolor |= a.Color!=b.Color;
        }
        sourceWorld=next.World;
        simulation.Reset(next);
        if (recolor) UpdateTints();
        windTravel=0;
        if (previous.Camera!=next.Camera) SetCamera(next.Camera);
        return true;
    }

    private int Uniform(string name)
    {
        int location = Raylib.GetShaderLocation(shader, name);
        return location >= 0 ? location : throw new InvalidOperationException(name);
    }

    private static GpuMesh Upload(MeshGeometry3D source, bool animated=false)
    {
        var mesh = new GpuMesh(source.Positions.Count, source.TriangleIndices.Count / 3);
        try
        {
            mesh.AllocVertices();
            mesh.AllocNormals();
            mesh.AllocTexCoords();
            var coords=mesh.TexCoordsAs<Vector2>();
            for(int i=0;i<mesh.VertexCount;i++)
            {
                var uv=source.TextureCoordinates.Count==0 ? default : source.TextureCoordinates[i];
                coords[i]=new Vector2((float)uv.X,(float)uv.Y);
            }
            mesh.AllocIndices();
            var pos = mesh.VerticesAs<Vector3>();
            var normals = mesh.NormalsAs<Vector3>();
            var ids = mesh.IndicesAs<ushort>();
            if (mesh.VertexCount != source.Positions.Count || mesh.TriangleCount * 3 != source.TriangleIndices.Count)
                throw new InvalidDataException("Неверное число вершин или треугольников.");
            normals[..mesh.VertexCount].Clear();
            for (int i = 0; i < source.Positions.Count; i++)
            {
                var p = source.Positions[i];
                pos[i] = new((float)p.X,(float)p.Y,(float)p.Z);
                if (source.Normals.Count == 0) continue;
                var n = source.Normals[i];
                normals[i] = new((float)n.X,(float)n.Y,(float)n.Z);
            }
            for (int i = 0; i < source.TriangleIndices.Count; i++)
                ids[i] = checked((ushort)source.TriangleIndices[i]);
            if (source.Normals.Count == 0)
            {
                for (int i = 0; i < source.TriangleIndices.Count; i += 3)
                {
                    int a = ids[i], b = ids[i+1], c = ids[i+2];
                    var n = Vector3.Cross(pos[b] - pos[a], pos[c] - pos[a]);
                    normals[a] += n;
                    normals[b] += n;
                    normals[c] += n;
                }
                for (int i = 0; i < source.Positions.Count; i++)
                    normals[i] = normals[i].LengthSquared() > 1e-18f ? Vector3.Normalize(normals[i]) : Vector3.UnitY;
            }
            Raylib.UploadMesh(ref mesh, animated);
            return mesh;
        }
        catch { Raylib.UnloadMesh(mesh); throw; }
    }

    internal void Render(IReadOnlyDictionary<string,double?> sample, double elapsed, byte[] rgba)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (rgba.Length != Width * Height * 4) throw new ArgumentException(nameof(rgba));
        double before = simulation.Time;
        simulation.Step(sourceWorld, sample, elapsed);
        // Use advanced simulation time (including fixed ticks), once even if MSAA replays the draw.
        if (background != null) windTravel += (simulation.Time - before) * simulation.Environment["wind"];
        Raylib.BeginTextureMode(target);
        try
        {
            antialias?.Bind();
            DrawScene();
            if (antialias != null && !antialias.Resolve(target))
            {
                // Resolve rebound the native target. Replay without advancing time.
                antialias.Dispose();
                antialias = null;
                Rlgl.EnableBackfaceCulling();
                DrawScene();
            }
            LiveSceneRenderer.ReadPixels(Width, Height, rgba);
        }
        finally
        {
            Rlgl.EnableBackfaceCulling();
            Rlgl.DisableDepthTest();
            Raylib.EndTextureMode();
        }
        Raylib.PollInputEvents();
    }

    private void DrawScene()
    {
        var world = simulation.Environment;
        DrawBackground(world, simulation.Time);
        Rlgl.DrawRenderBatchActive();
        Rlgl.EnableDepthTest();
        Rlgl.DisableBackfaceCulling();
        var material = original;
        material.Shader = shader;
        if (casters>=0)
        {
            Span<Vector4> balls=stackalloc Vector4[8];
            balls.Clear();
            int count=0;
            foreach(var b in simulation.Bodies)
            {
                if (!b.Round || b.Weight==0) continue;
                var p=b.Position;
                balls[count++]=new((float)p.X,(float)p.Y,(float)p.Z,(float)b.Radius);
                if (count==balls.Length) break;
            }
            Raylib.SetShaderValueV(shader,casters,balls,ShaderUniformDataType.Vec4,balls.Length);
        }
        Set(keyLight, new((float)world["lightX"],(float)world["lightY"],(float)world["lightZ"],(float)world["power"]));
        Set(fillLight, new((float)world["fillX"],(float)world["fillY"],(float)world["fillZ"],(float)world["fillPower"]));
        Set(edgeLight, new((float)world["rimX"],(float)world["rimY"],(float)world["rimZ"],(float)world["rimPower"]));
        if (world.Ocean && !lake)
        {
            Set(rowX, new(1,0,0,0));
            Set(rowY, new(0,1,0,0));
            Set(rowZ, new(0,0,1,0));
            Set(ocean, new((float)world["water"], (float)world["waves"],
                (float)(simulation.Time * (1 + Math.Abs(world["wind"]) * .35)), 1));
            Raylib.DrawMesh(water, material, Matrix4x4.Identity);
        }
        Set(ocean, Vector4.Zero);
        if (lake)
        {
            var plane=new Vector4((float)world["water"],(float)world["waves"],
                (float)(simulation.Time*(1+Math.Abs(world["wind"])*.35)), -1);
            Set(shoreline,plane);
            foreach (var (item,mesh,tint) in objects) DrawObject(item,mesh,tint,material);
            plane.W=1;
            Set(shoreline,plane);
        }
        foreach (var (item,mesh,tint) in objects) DrawObject(item,mesh,tint,material);
        Rlgl.DisableDepthTest();
        for (int i = 0; drawWeather && i < 420 * world["fall"]; i++)
        {
            var (x,y) = world.Drop(i, simulation.Time);
            var p = new Vector2((float)(Width*x), (float)(Height*(1-y)));
            if (world.Snow) Raylib.DrawCircleV(p, 1+i%3, new Color(228,248,255,190));
            else Raylib.DrawLineV(p, p + new Vector2((float)(world["wind"]*1.6), -12), new Color(165,212,255,110));
        }
        Rlgl.DrawRenderBatchActive();
    }

    // Environment shader hook. Keep the current 960x480 framebuffer bound and
    // finish any shader mode here, before the depth-tested water and meshes.
    private void DrawBackground(World world, double seconds)
    {
        Raylib.ClearBackground(new Color(16, 17, 20, 255));
        if (background!=null)
        {
            background.Project(simulation);
            background.Draw(world,seconds,windTravel,Width,Height);
            return;
        }
        Raylib.DrawCircleGradient(new Vector2(Width / 2f, Height / 2f), 560,
            new Color(30,43,66,255), new Color(16,17,20,255));
    }

    private void Set(int location, Vector4 value) =>
        Raylib.SetShaderValue(shader, location, value, ShaderUniformDataType.Vec4);

    public unsafe void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (water.VertexCount > 0) Raylib.UnloadMesh(water);
        foreach (var item in objects) Raylib.UnloadMesh(item.Mesh);
        if (original.Maps != null)
        {
            foreach (var slot in new[]{MaterialMapIndex.Albedo, MaterialMapIndex.Metalness, MaterialMapIndex.Normal, MaterialMapIndex.Emission})
                original.Maps[(int)slot].Texture = default;
            Raylib.UnloadMaterial(original);
        }
        foreach(var map in maps.Values) Raylib.UnloadTexture(map);
        if (shader.Id != 0 && shader.Id != Rlgl.GetShaderIdDefault()) Raylib.UnloadShader(shader);
        background?.Dispose();
        antialias?.Dispose();
        if (target.Id != 0) Raylib.UnloadRenderTexture(target);
    }
}
