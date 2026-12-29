using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media.Imaging;
using SharpGLTF.Schema2;
using MeshGeometry = System.Windows.Media.Media3D.MeshGeometry3D;

namespace JungleScreen.Scenes;

internal static class Picture
{
    private static readonly ConditionalWeakTable<byte[],BitmapSource> Cache = new();
    internal static int Pixels(byte[] data)
    {
        var image = Decode(data);
        return image.PixelWidth * image.PixelHeight;
    }
    internal static BitmapSource Decode(byte[] data) => Cache.GetValue(data, bytes =>
    {
        if (bytes.Length is < 8 or > 8388608)
            throw new InvalidDataException("Текстура должна занимать до 8 МиБ.");
        using var stream = new MemoryStream(bytes, false);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        if (decoder is not (PngBitmapDecoder or JpegBitmapDecoder) || decoder.Frames.Count != 1)
            throw new InvalidDataException("Нужен одиночный PNG или JPEG.");
        var frame = decoder.Frames[0];
        if (frame.PixelWidth is < 1 or > 2048 || frame.PixelHeight is < 1 or > 2048)
            throw new InvalidDataException("Текстура больше 2048 × 2048.");
        var result = new CachedBitmap(frame, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        result.Freeze();
        return result;
    });
}

// One embedded file, no duplicated expanded mesh arrays on disk.
internal sealed class GeometryConverter : JsonConverter<GeometryData>
{
    private readonly bool canRead;
    public GeometryConverter() { }
    internal GeometryConverter(bool canRead) => this.canRead=canRead;
    private record Legacy(float[] Positions, int[] Indices);
    private int pixels, encoded, vertices, faces;
    public override GeometryData Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (!canRead) throw new JsonException("Загрузите модель из локального файла сцены.");
        GeometryData geometry;
        if (reader.TokenType == JsonTokenType.String)
        {
            var bytes = reader.GetBytesFromBase64();
            if ((encoded += bytes.Length) > 33554432) throw new InvalidDataException("Суммарный размер GLB больше 32 МиБ.");
            geometry = Glb.Parse(bytes);
            pixels += geometry.Asset?.Pixels ?? 0;
            if (pixels > 16777216) throw new InvalidDataException("В сцене больше 16 Мп текстур.");
        }
        else
        {
            var data = JsonSerializer.Deserialize<Legacy>(ref reader, options) ?? throw new JsonException();
            geometry = new(data.Positions,data.Indices);
        }
        GeometryData.CheckBudget(vertices += geometry.Positions.Length/3, faces += geometry.Indices.Length/3);
        return geometry;
    }
    public override void Write(Utf8JsonWriter writer, GeometryData value, JsonSerializerOptions options)
    {
        if (value.Asset != null) writer.WriteBase64StringValue(value.Asset.Bytes);
        else JsonSerializer.Serialize(writer,new Legacy(value.Positions,value.Indices),options);
    }
}

internal sealed class SurfaceData
{
    internal required Vector3[] Points;
    internal required int[] Triangles;
    internal Vector2[]? UV;
    internal Vector3[]? Normals; // Authored in local space, like Points. Shared across views.
    internal Vector4 Tint = Vector4.One;
    internal float Metal, Rough = .45f;
    internal byte[]? ColorMap, PackedMap, NormalMap, EmissionMap;
    internal Vector3 Emission;
    internal Node? Node;
    internal Vector4[]? Weights, Joints;
    internal Matrix4x4 Center = Matrix4x4.Identity;

    internal void Pose(Span<Vector3> output, Animation? animation, float t, Span<Vector3> normals = default)
    {
        Matrix4x4 World(Node n) => (animation == null ? n.WorldMatrix : n.GetWorldMatrix(animation,t)) * Center;
        if (Node?.Skin is not { } skin)
        {
            var matrix = Node == null ? Matrix4x4.Identity : World(Node);
            for (int i=0; i<Points.Length; i++) output[i] = Vector3.Transform(Points[i],matrix);
            if (normals.IsEmpty) return;
            if (Normals != null && Matrix4x4.Invert(matrix,out var inverse))
            {
                var normalMatrix = Matrix4x4.Transpose(inverse);
                for (int i=0; i<Normals.Length; i++)
                    normals[i] = Unit(Vector3.TransformNormal(Normals[i],normalMatrix));
            }
            else FaceNormals(output,normals);
            return;
        }
        Span<Matrix4x4> palette = stackalloc Matrix4x4[skin.JointsCount];
        for (int j=0; j<skin.JointsCount; j++)
        {
            var (joint,inverse) = skin.GetJoint(j);
            palette[j] = inverse * World(joint);
        }
        for (int i=0; i<Points.Length; i++)
        {
            Vector4 w = Weights![i], j = Joints![i];
            var p = Points[i];
            var v = Vector3.Zero;
            for (int k=0; k<4; k++)
                if (w[k] > 0) v += Vector3.Transform(p,palette[(int)j[k]]) * w[k];
            output[i] = v;
        }
        if (!normals.IsEmpty) FaceNormals(output,normals);
    }

    private static Vector3 Unit(Vector3 v)
    {
        float length = v.LengthSquared();
        return length > 0 && float.IsFinite(length) ? v / MathF.Sqrt(length) : Vector3.UnitY;
    }

    private void FaceNormals(ReadOnlySpan<Vector3> points, Span<Vector3> normals)
    {
        normals.Clear();
        for (int i=0; i<Triangles.Length; i+=3)
        {
            int a=Triangles[i], b=Triangles[i+1], c=Triangles[i+2];
            var normal=Vector3.Cross(points[b]-points[a],points[c]-points[a]);
            normals[a]+=normal; normals[b]+=normal; normals[c]+=normal;
        }
        for (int i=0; i<normals.Length; i++) normals[i]=Unit(normals[i]);
    }

    internal MeshGeometry Mesh()
    {
        var mesh = new MeshGeometry();
        var points = new Vector3[Points.Length];
        var normals = Normals == null ? Array.Empty<Vector3>() : new Vector3[Points.Length];
        Pose(points,null,0,normals);
        for (int i=0; i<points.Length; i++)
        {
            var p = points[i];
            mesh.Positions.Add(new(p.X,p.Y,p.Z));
            if (UV != null) mesh.TextureCoordinates.Add(new(UV[i].X,UV[i].Y));
            if (normals.Length != 0)
            {
                var n = normals[i];
                mesh.Normals.Add(new(n.X,n.Y,n.Z));
            }
        }
        foreach (var id in Triangles) mesh.TriangleIndices.Add(id);
        return mesh;
    }
}

internal sealed class GlbAsset(byte[] bytes)
{
    internal readonly byte[] Bytes = bytes;
    internal readonly List<SurfaceData> Surfaces = [];
    internal Animation[] Clips = [];
    internal int Pixels;

    internal static GeometryData Load(byte[] bytes, JsonElement root)
    {
        static void Require(bool ok)
        {
            if (!ok) throw new InvalidDataException("Проверьте GLB, типы данных, лимиты и встроенные ресурсы.");
        }
        // Reject references and pathological counts before the library creates its object graph.
        Require(!root.TryGetProperty("extensionsRequired",out _));
        var buffers = root.GetProperty("buffers");
        Require(buffers.GetArrayLength()==1 && !buffers[0].TryGetProperty("uri",out _));
        if (root.TryGetProperty("images",out var images))
        {
            Require(images.GetArrayLength() <= 32);
            foreach (var image in images.EnumerateArray())
                Require(!image.TryGetProperty("uri",out _) && image.TryGetProperty("bufferView",out _) &&
                    image.GetProperty("mimeType").GetString() is "image/png" or "image/jpeg");
        }
        var nodes = root.GetProperty("nodes");
        Require(nodes.GetArrayLength() <= 1024);
        var parents = Enumerable.Repeat(-1,nodes.GetArrayLength()).ToArray();
        int nodeIndex = 0;
        foreach (var n in nodes.EnumerateArray())
        {
            if (n.TryGetProperty("children",out var children))
                foreach (var child in children.EnumerateArray())
                {
                    int j = child.GetInt32();
                    Require(parents[j] == -1);
                    parents[j] = nodeIndex;
                }
            nodeIndex++;
        }
        for (int j=0; j<parents.Length; j++)
            for (int k=j, depth=0; k>=0; k=parents[k]) Require(depth++ <= 32);
        long total=0;
        foreach (var a in root.GetProperty("accessors").EnumerateArray())
        {
            int count=a.GetProperty("count").GetInt32();
            Require(count is > 0 and <= 120000 && (total+=count)<=1000000 && !a.TryGetProperty("sparse",out _));
        }
        var model = ModelRoot.ParseGLB(bytes);
        var asset = new GlbAsset(bytes) { Clips = model.LogicalAnimations.ToArray() };
        Require(asset.Clips.Length <= 32 && asset.Clips.All(c=>float.IsFinite(c.Duration)));
        var maps = new Dictionary<int,byte[]>();
        var vertices = new List<Vector3>();
        var triangles = new List<int>();
        foreach (var n in Node.Flatten(model.DefaultScene))
        {
            if (n.Mesh == null) continue;
            foreach (var primitive in n.Mesh.Primitives)
            {
                Require(asset.Surfaces.Count < 64 && primitive.MorphTargetsCount == 0 &&
                    primitive.DrawPrimitiveType == PrimitiveType.TRIANGLES);
                var p = primitive.GetVertexAccessor("POSITION").AsVector3Array().ToArray();
                var indices = primitive.GetTriangleIndices().SelectMany(t=>new[]{t.Item1,t.Item2,t.Item3}).ToArray();
                GeometryData.CheckBudget(vertices.Count+p.Length,(triangles.Count+indices.Length)/3);
                Require(p.Length >= 3 && indices.Length > 0 && indices.All(x=>x>=0 && x<p.Length));
                var surface = new SurfaceData { Points=p, Triangles=indices, Node=n,
                    UV=primitive.GetVertexAccessor("TEXCOORD_0")?.AsVector2Array().ToArray() };
                if (surface.UV != null) Require(surface.UV.Length == p.Length &&
                    surface.UV.All(uv=>float.IsFinite(uv.X) && float.IsFinite(uv.Y)));
                if (n.Skin is { } skin)
                {
                    Require(skin.JointsCount is > 0 and <= 128 && primitive.GetVertexAccessor("WEIGHTS_1")==null);
                    surface.Weights = primitive.GetVertexAccessor("WEIGHTS_0").AsVector4Array().ToArray();
                    surface.Joints = primitive.GetVertexAccessor("JOINTS_0").AsVector4Array().ToArray();
                    Require(surface.Weights.Length==p.Length && surface.Joints.Length==p.Length);
                    for (int i=0;i<p.Length;i++)
                    {
                        var w=surface.Weights[i];
                        float sum=Vector4.Dot(w, Vector4.One);
                        Require(float.IsFinite(sum) && sum > .001f);
                        for (int k=0;k<4;k++) Require(w[k]>=0 && surface.Joints[i][k]>=0 && surface.Joints[i][k]<skin.JointsCount);
                        surface.Weights[i]=w/sum;
                    }
                }
                else
                {
                    if (n.WorldMatrix.GetDeterminant() < 0)
                        for (int i=0; i<indices.Length; i+=3) (indices[i],indices[i+1])=(indices[i+1],indices[i]);
                    if (primitive.GetVertexAccessor("NORMAL") is { } normals)
                    {
                        surface.Normals=normals.AsVector3Array().ToArray();
                        Require(surface.Normals.Length==p.Length && surface.Normals.All(v=>float.IsFinite(v.LengthSquared())));
                    }
                }
                if (primitive.Material is { } mat)
                {
                    byte[]? Map(string key)
                    {
                        var channel=mat.FindChannel(key);
                        if (channel?.Texture?.PrimaryImage is not { } image) return null;
                        Require(channel.Value.TextureCoordinate==0 && surface.UV!=null);
                        if (maps.TryGetValue(image.LogicalIndex,out var cached)) return cached;
                        var data=image.Content.Content.ToArray();
                        asset.Pixels+=Picture.Pixels(data);
                        Require(asset.Pixels<=16777216);
                        return maps[image.LogicalIndex]=data;
                    }
                    surface.Tint=mat.FindChannel("BaseColor")?.Color ?? Vector4.One;
                    surface.ColorMap=Map("BaseColor");
                    surface.PackedMap=Map("MetallicRoughness");
                    surface.NormalMap=Map("Normal");
                    surface.EmissionMap=Map("Emissive");
                    var emission=mat.FindChannel("Emissive")?.Color ?? Vector4.Zero;
                    surface.Emission=new(emission.X,emission.Y,emission.Z);
                    if (mat.FindChannel("MetallicRoughness") is { } mr)
                    {
                        surface.Metal=mr.GetFactor("MetallicFactor");
                        surface.Rough=mr.GetFactor("RoughnessFactor");
                    }
                }
                int offset=vertices.Count;
                var bind=new Vector3[p.Length];
                surface.Pose(bind,null,0);
                vertices.AddRange(bind);
                triangles.AddRange(indices.Select(i=>i+offset));
                asset.Surfaces.Add(surface);
            }
        }
        Require(vertices.Count>0);
        Vector3 min=vertices.Aggregate(Vector3.Min), max=vertices.Aggregate(Vector3.Max);
        var extent=max-min;
        float size=Math.Max(extent.X, Math.Max(extent.Y,extent.Z));
        Require(float.IsFinite(size) && size>0);
        var center=Matrix4x4.CreateTranslation(-(min+max)*.5f)*Matrix4x4.CreateScale(1/size);
        foreach (var surface in asset.Surfaces) surface.Center=center;
        var positions=new float[vertices.Count*3];
        for (int i=0;i<vertices.Count;i++) Vector3.Transform(vertices[i],center).CopyTo(positions,i*3);
        var geometry = new GeometryData(positions, triangles.ToArray()) { Asset=asset };
        geometry.Validate();
        return geometry;
    }
}
