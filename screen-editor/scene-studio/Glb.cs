using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using Quaternion = System.Numerics.Quaternion;
using System.Text.Json;
using System.Windows.Media.Media3D;

namespace JungleScreen.Scenes;

[System.Text.Json.Serialization.JsonConverter(typeof(GeometryConverter))]
internal sealed record GeometryData(float[] Positions, int[] Indices)
{
    internal GlbAsset? Asset { get; init; }
    internal static void CheckBudget(int vertices, int faces)
    {
        if (vertices > 40000 || faces > 40000)
            throw new InvalidDataException("Предел сцены — 40 000 импортированных вершин и 40 000 треугольников.");
    }

    internal void Validate()
    {
        int count = Positions.Length / 3;
        CheckBudget(count, Indices.Length / 3);
        if (count < 3 || Positions.Length % 3 != 0 || Indices.Length < 3 || Indices.Length % 3 != 0 ||
            Positions.Any(x => !float.IsFinite(x) || Math.Abs(x) > 1) || Indices.Any(i => i < 0 || i >= count))
            throw new InvalidDataException("Неверные координаты или индексы модели.");
    }

    internal MeshGeometry3D Mesh()
    {
        var mesh = new MeshGeometry3D();
        for (int i = 0; i < Positions.Length; i += 3)
            mesh.Positions.Add(new(Positions[i], Positions[i + 1], Positions[i + 2]));
        foreach (int i in Indices) mesh.TriangleIndices.Add(i);
        mesh.Freeze();
        return mesh;
    }
}

// The compact positions/indices representation cannot retain UVs or authored normals.
internal sealed class Glb(JsonElement root, byte[] data)
{
    private readonly List<Vector3> points = [];
    private readonly List<int> indices = [];
    private readonly HashSet<int> visited = [];
    private static InvalidDataException Unsupported() => new(
        "Нужен GLB 2.0 с треугольниками и встроенными ресурсами без сжатия.");

    internal static GeometryData Read(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length is < 28 or > 33554432) throw new InvalidDataException("Ожидается GLB до 32 МиБ.");
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return Parse(bytes);
    }

    internal static GeometryData Parse(byte[] bytes)
    {
        if (bytes.Length is < 28 or > 33554432) throw Unsupported();
        using var file = new MemoryStream(bytes, false);
        using var input = new BinaryReader(file);
        if (input.ReadUInt32() != 0x46546C67 || input.ReadUInt32() != 2 || input.ReadUInt32() != file.Length)
            throw Unsupported();
        byte[] Chunk(uint type)
        {
            uint length = input.ReadUInt32();
            if (input.ReadUInt32() != type || length % 4 != 0 || length > file.Length - file.Position) throw Unsupported();
            return input.ReadBytes((int)length);
        }
        using var doc = JsonDocument.Parse(Chunk(0x4E4F534A), new() { MaxDepth = 32, AllowDuplicateProperties = false });
        var bin = Chunk(0x004E4942);
        if (file.Position != file.Length) throw Unsupported();
        try
        {
            var root = doc.RootElement;
            static void NoExternalReferences(JsonElement element)
            {
                if (element.ValueKind == JsonValueKind.Array)
                    foreach (var value in element.EnumerateArray()) NoExternalReferences(value);
                if (element.ValueKind == JsonValueKind.Object)
                    foreach (var property in element.EnumerateObject())
                    {
                        if (property.NameEquals("uri")) throw Unsupported();
                        NoExternalReferences(property.Value);
                    }
            }
            NoExternalReferences(root);
            static bool HasSurfaceAttributes(JsonElement primitive)
            {
                var attributes = primitive.GetProperty("attributes");
                return attributes.TryGetProperty("TEXCOORD_0",out _) || attributes.TryGetProperty("NORMAL",out _);
            }
            if (new[] { "animations","skins","materials","images","textures" }.Any(k => root.TryGetProperty(k,out _)) ||
                root.GetProperty("meshes").EnumerateArray().Any(mesh =>
                    mesh.GetProperty("primitives").EnumerateArray().Any(HasSurfaceAttributes)))
                return GlbAsset.Load(bytes,root);
            return new Glb(root, bin).Convert();
        }
        catch (Exception ex) when (ex is not (InvalidDataException or OutOfMemoryException))
        { throw new InvalidDataException("Проверьте структуру GLB и встроенные ресурсы.",ex); }

    }

    private GeometryData Convert()
    {
        var buffers = root.GetProperty("buffers");
        if (root.GetProperty("asset").GetProperty("version").GetString() != "2.0" ||
            buffers.GetArrayLength() != 1 || buffers[0].TryGetProperty("uri", out _) ||
            data.Length - (long)buffers[0].GetProperty("byteLength").GetInt32() is < 0 or > 3 ||
            root.TryGetProperty("skins", out _) || root.TryGetProperty("animations", out _) ||
            root.TryGetProperty("extensionsRequired", out _)) throw Unsupported();
        int scene = Int(root, "scene", 0);
        foreach (var node in root.GetProperty("scenes")[scene].GetProperty("nodes").EnumerateArray())
            Visit(node.GetInt32(), Matrix4x4.Identity, 0);
        if (points.Count == 0) throw Unsupported();
        var min = points.Aggregate(Vector3.Min);
        var max = points.Aggregate(Vector3.Max);
        var size = max - min;
        float scale = Math.Max(size.X, Math.Max(size.Y, size.Z));
        if (!float.IsFinite(scale) || scale <= 0) throw Unsupported();
        var coordinates = new float[points.Count * 3];
        for (int i = 0; i < points.Count; i++)
            ((points[i] - min) / scale - size / scale * .5f).CopyTo(coordinates, i * 3);
        var result = new GeometryData(coordinates, indices.ToArray());
        result.Validate();
        return result;
    }

    private static int Int(JsonElement item, string key, int fallback) =>
        item.TryGetProperty(key, out var value) ? value.GetInt32() : fallback;

    private void Visit(int index, Matrix4x4 parent, int depth)
    {
        if (depth > 32 || !visited.Add(index) || visited.Count > 1024) throw Unsupported();
        var node = root.GetProperty("nodes")[index];
        Vector3 Vector(string key, Vector3 fallback) => node.TryGetProperty(key, out var v)
            ? new(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle()) : fallback;
        Matrix4x4 local;
        if (node.TryGetProperty("matrix", out var matrix))
        {
            if (matrix.GetArrayLength() != 16) throw Unsupported();
            var m = matrix.EnumerateArray().Select(x => x.GetSingle()).ToArray();
            local = new(m[0],m[1],m[2],m[3],m[4],m[5],m[6],m[7],m[8],m[9],m[10],m[11],m[12],m[13],m[14],m[15]);
        }
        else
        {
            var rotation = node.TryGetProperty("rotation", out var q)
                ? Quaternion.Normalize(new(q[0].GetSingle(), q[1].GetSingle(), q[2].GetSingle(), q[3].GetSingle()))
                : Quaternion.Identity;
            local = Matrix4x4.CreateScale(Vector("scale", Vector3.One)) * Matrix4x4.CreateFromQuaternion(rotation)
                * Matrix4x4.CreateTranslation(Vector("translation", Vector3.Zero));
        }
        var world = local * parent;
        if (node.TryGetProperty("mesh", out var mesh))
            foreach (var item in root.GetProperty("meshes")[mesh.GetInt32()].GetProperty("primitives").EnumerateArray())
                Append(item, world);
        if (node.TryGetProperty("children", out var children))
            foreach (var child in children.EnumerateArray()) Visit(child.GetInt32(), world, depth + 1);
    }

    private (int Offset, int Step, int Count, int Width) Access(int id, bool position)
    {
        var a = root.GetProperty("accessors")[id];
        var view = root.GetProperty("bufferViews")[a.GetProperty("bufferView").GetInt32()];
        if (a.TryGetProperty("sparse", out _) || view.TryGetProperty("extensions", out _) ||
            view.GetProperty("buffer").GetInt32() != 0 || a.GetProperty("type").GetString() != (position ? "VEC3" : "SCALAR"))
            throw Unsupported();
        int width = a.GetProperty("componentType").GetInt32() switch
        {
            5126 when position => 12, 5121 when !position => 1, 5123 when !position => 2,
            5125 when !position => 4, _ => throw Unsupported()
        };
        int offset = Int(view, "byteOffset", 0), relative = Int(a, "byteOffset", 0);
        int length = view.GetProperty("byteLength").GetInt32(), step = Int(view, "byteStride", width);
        int count = a.GetProperty("count").GetInt32();
        if (offset < 0 || relative < 0 || step < width || step > 252 || count < 1 ||
            (long)relative + (count - 1L) * step + width > length ||
            (long)offset + length > root.GetProperty("buffers")[0].GetProperty("byteLength").GetInt32()) throw Unsupported();
        return (offset + relative, step, count, width);
    }

    private void Append(JsonElement item, Matrix4x4 world)
    {
        if (Int(item, "mode", 4) != 4 || item.TryGetProperty("targets", out _)) throw Unsupported();
        var pos = Access(item.GetProperty("attributes").GetProperty("POSITION").GetInt32(), true);
        bool indexed = item.TryGetProperty("indices", out var id);
        var ix = indexed ? Access(id.GetInt32(), false) : default;
        int n = indexed ? ix.Count : pos.Count;
        if (n % 3 != 0) throw Unsupported();
        int start = points.Count;
        GeometryData.CheckBudget(start + pos.Count, (indices.Count + n) / 3);
        for (int i = 0; i < pos.Count; i++)
        {
            int p = pos.Offset + i * pos.Step;
            Vector3 point = new(BitConverter.ToSingle(data,p), BitConverter.ToSingle(data,p+4), BitConverter.ToSingle(data,p+8));
            points.Add(Vector3.Transform(point, world));
        }
        int first = indices.Count;
        for (int i = 0; i < n; i++)
        {
            int at = ix.Offset + i * ix.Step;
            int number = ix.Width switch
            {
                1 => data[at], 2 => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)),
                4 => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at)), _ => i
            };
            if (number < 0 || number >= pos.Count) throw Unsupported();
            indices.Add(start + number);
        }
        if (world.GetDeterminant() < 0)
            for (int i = first; i < indices.Count; i += 3)
                (indices[i], indices[i+1]) = (indices[i+1], indices[i]);
    }
}
