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
    private const string Vertex = """
        #version 330
        in vec3 vertexPosition;
        in vec2 vertexTexCoord;
        out vec2 tex;
        in vec3 vertexNormal;
        uniform vec4 rowX, rowY, rowZ;
        uniform vec3 eye;
        out vec3 normal, position;
        uniform vec4 ocean;
        float surface(vec2 p) {
            float x=p.x, z=p.y, t=ocean.z;
            return ocean.x + ocean.y*(.32*sin(2.4*x+1.1*z-2.*t)+.17*sin(3.3*z-x+2.5*t)+.07*sin(6.*x+4.*z-4.*t));
        }
        void main() {
            tex=vertexTexCoord;
            mat3 basis = transpose(mat3(rowX.xyz, rowY.xyz, rowZ.xyz));
            vec3 p = basis * vertexPosition + vec3(rowX.w, rowY.w, rowZ.w);
            if (ocean.w > .5) p.y=surface(p.xz);
            position=p;
            vec3 right = normalize(cross(vec3(0,1,0), eye));
            vec3 up = cross(eye, right);
            gl_Position = vec4(dot(p,right)/5.2, -dot(p,up)/2.6, -dot(p,eye)/24., 1.);
            normal = transpose(inverse(basis)) * vertexNormal;
            if (ocean.w > .5) normal=vec3(p.y-surface(p.xz+vec2(.02,0)),.02,p.y-surface(p.xz+vec2(0,.02)));
        }
        """;
    private const string Fragment = """
        #version 330
        in vec3 normal, position;
        in vec2 tex;
        uniform vec4 lamp, ocean, fillLight, edgeLight, uv, pbr, emission, mapFlags;
        uniform sampler2D baseMap, packedMap, normalMap, emissionMap;
        uniform vec3 eye;
        uniform vec4 paint;
        out vec4 finalColor;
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
                vec4 albedo=mapFlags.x>.5 ? texture(baseMap,st) : vec4(1.);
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
            }
            finalColor=vec4(rgb,1.);
        }
        """;


    private readonly Dynamics simulation = new();
    private readonly World sourceWorld;
    private readonly int ocean;
    private readonly GpuMesh water;
    private readonly RenderTexture2D target;
    private readonly Material original;
    private readonly Shader shader;
    private readonly int rowX, rowY, rowZ, paint;
    private bool disposed;

    internal GpuScene(Scene scene)
    {
        sourceWorld = scene.World;
        simulation.Reset(scene);
        try
        {
            target = Raylib.LoadRenderTexture(960, 480);
            if (target.Id == 0 || !Rlgl.FramebufferComplete(target.Id)) throw new InvalidOperationException("3D framebuffer");
            shader = Raylib.LoadShaderFromMemory(Vertex, Fragment);
            if (shader.Id == 0 || shader.Id == Rlgl.GetShaderIdDefault()) throw new InvalidOperationException("3D shader");
            original = Raylib.LoadMaterialDefault();
            rowX = Uniform("rowX");
            rowY = Uniform("rowY");
            rowZ = Uniform("rowZ");
            paint = Uniform("paint");
            ocean = Uniform("ocean");
            InitMaps();
            if (sourceWorld.Ocean) water = Upload(Ocean.Grid(160, 128));
            var (sin, cos) = MathF.SinCos((float)scene.Camera * MathF.PI / 180);
            Raylib.SetShaderValue(shader, Uniform("eye"), Vector3.Normalize(new(sin, .32f, cos)), ShaderUniformDataType.Vec3);
            foreach (var part in scene.Objects)
            foreach (var item in Drawable.Split(part))
                objects.Add((item, Upload(item.Geometry,item.Animated)));
        }
        catch { Dispose(); throw; }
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
        if (rgba.Length != 960 * 480 * 4) throw new ArgumentException(nameof(rgba));
        var material = original;
        material.Shader = shader;
        Raylib.BeginTextureMode(target);
        try
        {
            Raylib.ClearBackground(new Color(16, 17, 20, 255));
            Raylib.DrawCircleGradient(new Vector2(480, 240), 560, new Color(30,43,66,255), new Color(16,17,20,255));
            Rlgl.DrawRenderBatchActive();
            Rlgl.EnableDepthTest();
            Rlgl.DisableBackfaceCulling();
            simulation.Step(sourceWorld, sample, elapsed);
            var world=simulation.Environment;
            Set(keyLight, new((float)world["lightX"],(float)world["lightY"],(float)world["lightZ"],(float)world["power"]));
            Set(fillLight, new((float)world["fillX"],(float)world["fillY"],(float)world["fillZ"],(float)world["fillPower"]));
            Set(edgeLight, new((float)world["rimX"],(float)world["rimY"],(float)world["rimZ"],(float)world["rimPower"]));
            if (world.Ocean)
            {
                Set(rowX, new(1,0,0,0));
                Set(rowY, new(0,1,0,0));
                Set(rowZ, new(0,0,1,0));
                Set(ocean, new((float)world["water"], (float)world["waves"],
                    (float)(simulation.Time * (1 + Math.Abs(world["wind"]) * .35)), 1));
                Raylib.DrawMesh(water, material, Matrix4x4.Identity);
            }
            Set(ocean, Vector4.Zero);
            foreach (var (item,mesh) in objects) DrawObject(item,mesh,material);
            Rlgl.DisableDepthTest();
            for (int i = 0; i < 420 * world["fall"]; i++)
            {
                var (x,y) = world.Drop(i, simulation.Time);
                int px = (int)(960*x), py = (int)(480*(1-y));
                if (world.Snow) Raylib.DrawCircle(px,py,1+i%3,new Color(228,248,255,190));
                else Raylib.DrawLine(px,py,px+(int)(world["wind"]*1.6),py-12,new Color(165,212,255,110));
            }
            Rlgl.DrawRenderBatchActive();
            LiveSceneRenderer.ReadPixels(960, 480, rgba);
        }
        finally
        {
            Rlgl.EnableBackfaceCulling();
            Rlgl.DisableDepthTest();
            Raylib.EndTextureMode();
        }
        Raylib.PollInputEvents();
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
        if (target.Id != 0) Raylib.UnloadRenderTexture(target);
    }
}
