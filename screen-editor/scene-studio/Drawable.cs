using System.Numerics;
using System.Windows.Media.Media3D;
using System.Windows;
using Color = System.Windows.Media.Color;

namespace JungleScreen.Scenes;

internal sealed class Drawable
{
    internal readonly Part Part;
    internal readonly SurfaceData? Surface;
    internal readonly MeshGeometry3D Geometry;
    internal readonly Vector3[] Points, Normals;
    internal readonly bool Animated;
    internal readonly byte[]? Texture;
    internal readonly Vector3 Tint;
    private readonly int[] indices;
    private float lastTime = float.NaN;

    internal static IEnumerable<Drawable> Split(Part p)
    {
        if (p.Geometry?.Asset is { } asset)
            foreach (var s in asset.Surfaces) yield return new(p,s);
        else yield return new(p,null);
    }

    private Drawable(Part p, SurfaceData? surface)
    {
        Part = p;
        Surface = surface;
        Animated = p.Geometry?.Asset?.Clips.Length > 0;
        Texture = p.Texture ?? surface?.ColorMap;
        var rgb = Convert.FromHexString(p.Color.AsSpan(1));
        var factor = surface?.Tint ?? Vector4.One;
        Tint = new Vector3(rgb[0],rgb[1],rgb[2])/255f *
            new Vector3(MathF.Sqrt(factor.X),MathF.Sqrt(factor.Y),MathF.Sqrt(factor.Z));
        Geometry = surface?.Mesh() ?? p.Geometry?.Mesh() ?? Mesh.For(p.Shape);
        if (Texture != null && Geometry.TextureCoordinates.Count == 0)
        {
            if (Geometry.IsFrozen) Geometry = Geometry.Clone();
            foreach (var point in Geometry.Positions)
            {
                double u = .5 + point.X, v = .5 - point.Y;
                if (p.Shape is "sphere" or "cylinder" or "ring")
                    u = .5 + Math.Atan2(point.Z,point.X)/Math.Tau;
                Geometry.TextureCoordinates.Add(new Point(u,v));
            }
        }
        Points = Animated ? new Vector3[Geometry.Positions.Count] : [];
        Normals = Animated ? new Vector3[Points.Length] : [];
        indices = surface?.Triangles ?? [];
    }

    internal bool Advance(double time)
    {
        if (!Animated) return false;
        var clip = Part.Geometry!.Asset!.Clips[Part.Clip];
        float t = clip.Duration > 0 ? (float)(time % clip.Duration) : 0;
        if (lastTime == t) return false;
        lastTime = t;
        Surface!.Pose(Points,clip,t,stackalloc Matrix4x4[128]);
        Array.Clear(Normals);
        for (int i=0;i<indices.Length;i+=3)
        {
            int a=indices[i], b=indices[i+1], c=indices[i+2];
            var normal=Vector3.Cross(Points[b]-Points[a],Points[c]-Points[a]);
            Normals[a]+=normal; Normals[b]+=normal; Normals[c]+=normal;
        }
        for (int i=0;i<Normals.Length;i++)
            Normals[i] = Normals[i].LengthSquared()>1e-16f ? Vector3.Normalize(Normals[i]) : Vector3.UnitY;
        return true;
    }

    internal Vector3 Albedo(BodyState b) => Tint * new Vector3((float)b["red"],(float)b["green"],(float)b["blue"]);
    internal Color ColorOf(BodyState b)
    {
        var c=Vector3.Clamp(Albedo(b),Vector3.Zero,Vector3.One)*255;
        return Color.FromRgb((byte)c.X,(byte)c.Y,(byte)c.Z);
    }

    internal float Factor(BodyState b, string key, float fallback) =>
        b.Part.Values.ContainsKey(key) || b.Part.Links.ContainsKey(key) || b.Part.Tracks.ContainsKey(key) ||
        b.Driven.Contains(key) ? (float)b[key] : fallback;
}
