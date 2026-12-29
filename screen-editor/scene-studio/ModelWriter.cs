using System.IO;
using System.Text;
using System.Text.Json;

namespace JungleScreen.Scenes;

internal static class ModelWriter
{
    // Local geometry, independent of the current sensor sample and animation time.
    internal static void Write(Part part, string path)
    {
        if (!path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Нужно расширение .glb");
        if (part.Geometry?.Asset is { } original)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllBytes(temp,original.Bytes); File.Move(temp,path,true); }
            finally { File.Delete(temp); }
            return;
        }
        var mesh = part.Geometry?.Mesh() ?? Mesh.For(part.Shape);
        var points = mesh.Positions;
        int v = points.Count * 12, f = mesh.TriangleIndices.Count * 4;
        var manifest = JsonSerializer.Serialize(new
        {
            asset = new { version = "2.0" },
            scene = 0, scenes = new[] { new { nodes = new[] { 0 } } }, nodes = new[] { new { mesh = 0 } },
            meshes = new[] { new { primitives = new[] { new { attributes = new { POSITION = 0 }, indices = 1 } } } },
            buffers = new[] { new { byteLength = v + f } },
            bufferViews = new[] { new { buffer = 0, byteOffset = 0, byteLength = v }, new { buffer = 0, byteOffset = v, byteLength = f } },
            accessors = new object[]
            {
                new { bufferView = 0, componentType = 5126, count = points.Count, type = "VEC3",
                    min = new[] { (float)points.Min(p=>p.X), (float)points.Min(p=>p.Y), (float)points.Min(p=>p.Z) },
                    max = new[] { (float)points.Max(p=>p.X), (float)points.Max(p=>p.Y), (float)points.Max(p=>p.Z) } },
                new { bufferView = 1, componentType = 5125, count = mesh.TriangleIndices.Count, type = "SCALAR" }
            }
        });
        var header = Encoding.UTF8.GetBytes(manifest.PadRight((manifest.Length + 3) & ~3));
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new BinaryWriter(new FileStream(tmp, FileMode.CreateNew, FileAccess.Write)))
            {
                file.Write(0x46546C67);
                file.Write(2);
                file.Write(28 + header.Length + v + f);
                file.Write(header.Length);
                file.Write(0x4E4F534A);
                file.Write(header);
                file.Write(v + f);
                file.Write(0x004E4942);
                foreach (var p in points) { file.Write((float)p.X); file.Write((float)p.Y); file.Write((float)p.Z); }
                foreach (int i in mesh.TriangleIndices) file.Write(i);
            }
            File.Move(tmp, path, true);
        }
        finally { File.Delete(tmp); }
    }
}
