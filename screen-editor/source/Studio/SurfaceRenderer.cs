using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using JungleScreen.Scenes;
using Raylib_cs;
using GpuMesh = Raylib_cs.Mesh;

namespace JungleScreen;

internal sealed partial class GpuScene
{
    private readonly Dictionary<byte[],Texture2D> maps = new();
    private readonly List<(Drawable Item,GpuMesh Mesh,Vector3 Tint)> objects = [];
    private int keyLight, fillLight, edgeLight, uv, pbr, emission, mapFlags;

    private unsafe void InitMaps()
    {
        keyLight = Uniform("lamp");
        fillLight = Uniform("fillLight");
        edgeLight = Uniform("edgeLight");
        uv = Uniform("uv");
        pbr = Uniform("pbr");
        emission = Uniform("emission");
        mapFlags = Uniform("mapFlags");
        shader.Locs[(int)ShaderLocationIndex.MapAlbedo] = Uniform("baseMap");
        shader.Locs[(int)ShaderLocationIndex.MapMetalness] = Uniform("packedMap");
        shader.Locs[(int)ShaderLocationIndex.MapNormal] = Uniform("normalMap");
        shader.Locs[(int)ShaderLocationIndex.MapEmission] = Uniform("emissionMap");
    }

    private unsafe Texture2D Texture(byte[]? bytes)
    {
        if (bytes == null) return new Texture2D { Id = Rlgl.GetTextureIdDefault() };
        if (maps.TryGetValue(bytes,out var tex)) return tex;
        var source = new FormatConvertedBitmap(Picture.Decode(bytes), PixelFormats.Bgra32, null, 0);
        int width=source.PixelWidth, height=source.PixelHeight;
        byte[] rgba=new byte[width*height*4];
        source.CopyPixels(rgba,width*4,0);
        for (int i=0;i<rgba.Length;i+=4) (rgba[i],rgba[i+2])=(rgba[i+2],rgba[i]);
        fixed (byte* ptr=rgba)
        {
            tex=Raylib.LoadTextureFromImage(new Raylib_cs.Image { Width=width,Height=height,Data=ptr,
                Format=Raylib_cs.PixelFormat.UncompressedR8G8B8A8, Mipmaps=1 });
        }
        if (tex.Id==0) throw new InvalidOperationException("Не удалось загрузить текстуру.");
        try
        {
            // MSAA covers triangle edges. Filter the material itself at its projected size.
            if (width > 1 || height > 1) Raylib.GenTextureMipmaps(ref tex);
            Raylib.SetTextureFilter(tex, tex.Mipmaps > 1 ? TextureFilter.Trilinear : TextureFilter.Bilinear);
            maps.Add(bytes, tex);
            return tex;
        }
        catch
        {
            Raylib.UnloadTexture(tex);
            throw;
        }
    }

    private void UpdateTints()
    {
        // Drawable retains its original part. Recompute from the material, not
        // by scaling the original tint: a previously black channel can turn on.
        foreach (ref var entry in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(objects))
        {
            var item=entry.Item;
            string color=simulation[item.Part.Id].Part.Color;
            if (color==item.Part.Color)
            {
                entry.Tint=item.Tint;
                continue;
            }
            var rgb=Convert.FromHexString(color.AsSpan(1));
            var factor=item.Surface?.Tint ?? Vector4.One;
            entry.Tint=new Vector3(rgb[0],rgb[1],rgb[2])/255f *
                Vector3.SquareRoot(new(factor.X,factor.Y,factor.Z));
        }
    }

    private void DrawObject(Drawable item, GpuMesh mesh, Vector3 tint, Material material)
    {
        var state=simulation[item.Part.Id];
        var m=state.Matrix;
        if (item.Advance(state.ClipTime))
        {
            Raylib.UpdateMeshBuffer<Vector3>(mesh,0,item.Points,0);
            Raylib.UpdateMeshBuffer<Vector3>(mesh,2,item.Normals,0);
        }
        Set(rowX, new((float)m.M11,(float)m.M21,(float)m.M31,(float)m.OffsetX));
        Set(rowY, new((float)m.M12,(float)m.M22,(float)m.M32,(float)m.OffsetY));
        Set(rowZ, new((float)m.M13,(float)m.M23,(float)m.M33,(float)m.OffsetZ));
        var rgb=new Vector3((float)state["red"],(float)state["green"],(float)state["blue"]);
        Set(paint, new(tint*rgb, (float)state.Glow));
        var s=item.Surface;
        Set(uv,new((float)state["tiling"],(float)state["u"],(float)state["v"],(float)state["mix"]));
        Set(pbr,new(item.Factor(state,"metal",s?.Metal ?? 0),item.Factor(state,"rough",s?.Rough ?? .45f),s?.Tint.W ?? 1,
            state.Round && state.Weight>0 ? 1:0));
        Set(emission,new(s?.Emission ?? Vector3.Zero,0));
        Set(mapFlags,new(item.Texture==null?0:1,s?.PackedMap==null?0:1,s?.NormalMap==null?0:1,s?.EmissionMap==null?0:1));
        Raylib.SetMaterialTexture(ref material,MaterialMapIndex.Albedo,Texture(item.Texture));
        Raylib.SetMaterialTexture(ref material,MaterialMapIndex.Metalness,Texture(s?.PackedMap));
        Raylib.SetMaterialTexture(ref material,MaterialMapIndex.Normal,Texture(s?.NormalMap));
        Raylib.SetMaterialTexture(ref material,MaterialMapIndex.Emission,Texture(s?.EmissionMap));
        Raylib.DrawMesh(mesh,material,Matrix4x4.Identity);
    }
}
