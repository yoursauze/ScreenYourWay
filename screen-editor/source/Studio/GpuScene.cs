using System.Numerics;
using MeshGeometry3D = System.Windows.Media.Media3D.MeshGeometry3D;
using JungleScreen.Scenes;
using Raylib_cs;
using SceneEngine.LiveScenes;
using GpuMesh = Raylib_cs.Mesh;

namespace JungleScreen;

// Reuse the hidden context, depth buffer and RGBA readback convention of the panel renderer.
internal sealed class GpuScene : IDisposable
{
    private const string Vertex = """
        #version 330
        in vec3 vertexPosition;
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
        uniform vec4 lamp, ocean;
        uniform vec3 eye;
        uniform vec4 paint;
        out vec4 finalColor;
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
            finalColor=vec4(rgb,1.);
        }
        """;

    private readonly List<(Part Part, GpuMesh Mesh, Vector3 Tint)> objects = [];
    private readonly Dynamics simulation = new();
    private readonly World world;
    private readonly int ocean;
    private readonly GpuMesh water;
    private readonly RenderTexture2D target;
    private readonly Material original;
    private readonly Shader shader;
    private readonly int rowX, rowY, rowZ, paint;
    private bool disposed;

    internal GpuScene(Scene scene)
    {
        world = scene.World;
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
            Set(Uniform("lamp"), new((float)world["lightX"], (float)world["lightY"], (float)world["lightZ"], (float)world["power"]));
            if (world.Ocean) water = Upload(Ocean.Grid(160, 128));
            var (sin, cos) = MathF.SinCos((float)scene.Camera * MathF.PI / 180);
            Raylib.SetShaderValue(shader, Uniform("eye"), Vector3.Normalize(new(sin, .32f, cos)), ShaderUniformDataType.Vec3);
            foreach (var part in scene.Objects)
            {
                var rgb = Convert.FromHexString(part.Color.AsSpan(1));
                var mesh = part.Geometry?.Mesh() ?? Scenes.Mesh.For(part.Shape);
                objects.Add((part, Upload(mesh), new Vector3(rgb[0],rgb[1],rgb[2]) / 255f));
            }
        }
        catch { Dispose(); throw; }
    }

    private int Uniform(string name)
    {
        int location = Raylib.GetShaderLocation(shader, name);
        return location >= 0 ? location : throw new InvalidOperationException(name);
    }

    private static GpuMesh Upload(MeshGeometry3D source)
    {
        var mesh = new GpuMesh(source.Positions.Count, source.TriangleIndices.Count / 3);
        try
        {
            mesh.AllocVertices();
            mesh.AllocNormals();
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
            Raylib.UploadMesh(ref mesh, false);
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
            simulation.Step(world, sample, elapsed);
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
            for (int i = 0; i < objects.Count; i++)
            {
                var (part, mesh, tint) = objects[i];
                var m = simulation[part.Id].Matrix;
                Set(rowX, new((float)m.M11,(float)m.M21,(float)m.M31,(float)m.OffsetX));
                Set(rowY, new((float)m.M12,(float)m.M22,(float)m.M32,(float)m.OffsetY));
                Set(rowZ, new((float)m.M13,(float)m.M23,(float)m.M33,(float)m.OffsetZ));
                Set(paint, new(tint, (float)simulation[part.Id].Glow));
                Raylib.DrawMesh(mesh, material, Matrix4x4.Identity);
            }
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
        if (original.Maps != null) Raylib.UnloadMaterial(original);
        if (shader.Id != 0 && shader.Id != Rlgl.GetShaderIdDefault()) Raylib.UnloadShader(shader);
        if (target.Id != 0) Raylib.UnloadRenderTexture(target);
    }
}
