using System.Windows.Media.Media3D;
using static System.Windows.Media.Media3D.Vector3D;

namespace JungleScreen.Scenes;

internal static class Contacts
{
    // All normals point from B to A. Negative depth is a separating gap.
    private readonly record struct Feature(Vector3D Normal, double Depth, int A = -1, int B = -1);
    // Retain all resting vertices through sub-pixel changes of tilt between ticks.
    private const double Skin = 1e-4;
    private static readonly Vector3D X = new(1,0,0), Y = new(0,1,0), Z = new(0,0,1);

    internal static void Collect(BodyState[] bodies, PhysicsSolver solver)
    {
        for (int i = 0; i < bodies.Length; i++)
        {
            var a = bodies[i];
            if (a.Part.Parent != null) continue;
            if (a.Weight > 0) Walls(a, solver);
            for (int j = 0; j < i; j++)
            {
                var b = bodies[j];
                if (b.Part.Parent != null || a.Weight + b.Weight == 0) continue;
                var delta = a.Position - b.Position;
                var bounds = a.Extent + b.Extent;
                if (Math.Abs(delta.X) > bounds.X + Skin || Math.Abs(delta.Y) > bounds.Y + Skin ||
                    Math.Abs(delta.Z) > bounds.Z + Skin) continue;
                var f = Measure(a, b, delta);
                if (f.Depth < -Skin) continue;
                if (a.Round || b.Round)
                {
                    var p = a.Round ? a.Position - f.Normal * a.Radius : b.Position + f.Normal * b.Radius;
                    solver.Add(a, b, f.Normal, p, f.Depth);
                }
                else if (f.A < 0) Face(b, a, f.B, f.Normal, solver);
                else if (f.B < 0) Face(a, b, f.A, -f.Normal, solver);
                else solver.Add(a, b, f.Normal, EdgePoint(a, b, f), f.Depth);
            }
        }
    }

    // Conservative advancement along a separating axis. Re-test at the resulting time,
    // since an edge or a corner may expose a different closest feature. Slow pairs cannot
    // cross their combined thickness in this interval and use the discrete manifold.
    internal static double SafeInterval(BodyState[] bodies, double dt, double minAngularInterval)
    {
        for (int i = 0; i < bodies.Length; i++)
        {
            var a = bodies[i];
            if (a.Part.Parent != null) continue;
            var v = a.Motion;
            if (a.Weight > 0)
            {
                LimitWall(2.5 + a.Position.Y - a.Extent.Y, -v.Y);
                LimitWall(3 - a.Position.Y, v.Y);
                LimitWall(5 - a.Extent.X - Math.CopySign(1, v.X) * a.Position.X, Math.Abs(v.X));
                LimitWall(4 - a.Extent.Z - Math.CopySign(1, v.Z) * a.Position.Z, Math.Abs(v.Z));
            }
            if (!a.Round && a.Spin.LengthSquared > 0)
            {
                double arc = Math.Min(.12, a.MinHalf / a.Radius);
                // Reserve part of the split budget for actual impacts. A large commanded
                // rotation of a thin object must not slow down the entire scene.
                dt = Math.Min(dt, Math.Max(minAngularInterval, arc / a.Spin.Length));
            }
            double sweep = a.SweepSpeed;
            for (int j = 0; j < i; j++)
            {
                var b = bodies[j];
                if (b.Part.Parent != null || a.Weight + b.Weight == 0) continue;
                var move = v - b.Motion;
                double travel = move.Length * dt, arc = (sweep + b.SweepSpeed) * dt;
                if (travel + arc < .5 * (a.MinHalf + b.MinHalf)) continue;
                var d = a.Position - b.Position;
                var bounds = a.Extent + b.Extent;
                if (Math.Abs(d.X) > bounds.X + Math.Abs(move.X) * dt + arc ||
                    Math.Abs(d.Y) > bounds.Y + Math.Abs(move.Y) * dt + arc ||
                    Math.Abs(d.Z) > bounds.Z + Math.Abs(move.Z) * dt + arc) continue;

                // Only an actual contact splits the whole scene. Conservative probes
                // (including near misses) spend no time or segments on other bodies.
                double t = 0, separation = d.Length + travel;
                for (int probe = 0; probe < 32; probe++)
                {
                    var f = Measure(a, b, d + move * t, t);
                    if (f.Depth >= -(t == 0 ? Skin : 1e-8))
                    {
                        if (t > 0) dt = t;
                        break;
                    }
                    double closing = -DotProduct(f.Normal, move) + AngularBound(a, f.Normal, separation + b.Radius)
                        + AngularBound(b, f.Normal, separation + a.Radius);
                    if (closing * (dt - t) <= -f.Depth) break;
                    t += -f.Depth / closing;
                }
            }
        }
        return dt;

        void LimitWall(double gap, double closing)
        {
            if (gap > Skin && gap < closing * dt) dt = gap / closing;
        }
    }

    // At impact the material point must also lie in the other body's swept
    // bounding sphere. Near a pivot the tip speed is a very loose bound.
    private static double AngularBound(BodyState body, Vector3D normal, double reach) =>
        body.Round ? 0 : CrossProduct(body.Spin, normal).Length * Math.Min(body.Radius, reach);

    private static Feature Measure(BodyState a, BodyState b, Vector3D d, double time = 0)
    {
        if (a.Round && b.Round)
        {
            double length = d.Length;
            return new(length > 1e-12 ? d / length : X, a.Radius + b.Radius - length);
        }

        var axesA = a.AxesAt(time);
        var axesB = b.AxesAt(time);
        var best = new Feature(default, double.PositiveInfinity);
        void Test(Vector3D n, int i, int j)
        {
            double dot = DotProduct(d, n);
            double overlap = a.Project(n, axesA) + b.Project(n, axesB) - Math.Abs(dot);
            // Prefer a face over a nearly parallel edge pair at a resting contact.
            double bias = i >= 0 && j >= 0 && overlap >= 0 ? 1e-7 : 0;
            if (overlap + bias < best.Depth) best = new(dot < 0 ? -n : n, overlap, i, j);
        }

        if (a.Round || b.Round)
        {
            var box = a.Round ? b : a;
            var axes = a.Round ? axesB : axesA;
            var closest = d;
            for (int i = 0; i < 3; i++)
            {
                var axis = axes[i];
                double h = box.HalfAt(i);
                closest -= axis * Math.Clamp(DotProduct(d, axis), -h, h);
                Test(axis, i, -1);
            }
            // Outside the box the closest point gives the exact sphere normal, including
            // corners. Inside, eject through the nearest face found above.
            double length = closest.Length;
            if (length > 1e-12) return new(closest / length, (a.Round ? a : b).Radius - length);
            return best;
        }

        for (int i = 0; i < 3; i++)
        {
            Test(axesA[i], i, -1);
            Test(axesB[i], -1, i);
        }
        for (int i = 0; i < 3; i++)
        for (int j = 0; j < 3; j++)
        {
            var axis = CrossProduct(axesA[i], axesB[j]);
            if (axis.LengthSquared > 1e-12) Test(axis / axis.Length, i, j);
        }
        return best;
    }

    // Clip the incident quad against the four side planes of the reference face.
    // Keeping the whole patch gives a box a support polygon instead of a pivot.
    private static void Face(BodyState reference, BodyState incident, int face, Vector3D outward, PhysicsSolver solver)
    {
        int axis = 0;
        for (int i = 1; i < 3; i++)
            if (Math.Abs(DotProduct(outward, incident.Axes[i])) > Math.Abs(DotProduct(outward, incident.Axes[axis]))) axis = i;
        int u = (axis + 1) % 3, v = (axis + 2) % 3;
        var center = incident.Position - incident.Axes[axis] * Math.CopySign(incident.HalfAt(axis), DotProduct(outward, incident.Axes[axis]));
        var x = incident.Axes[u] * incident.HalfAt(u);
        var y = incident.Axes[v] * incident.HalfAt(v);
        Span<Vector3D> poly = stackalloc Vector3D[12];
        Span<Vector3D> temp = stackalloc Vector3D[12];
        poly[0] = center - x - y; poly[1] = center + x - y;
        poly[2] = center + x + y; poly[3] = center - x + y;
        int count = 4;
        for (int i = 0; i < 3; i++)
        {
            if (i == face) continue;
            count = Clip(poly[..count], temp, reference.Position, reference.Axes[i], reference.HalfAt(i));
            count = Clip(temp[..count], poly, reference.Position, -reference.Axes[i], reference.HalfAt(i));
        }
        foreach (var p in poly[..count])
        {
            double depth = reference.HalfAt(face) - DotProduct(p - reference.Position, outward);
            if (depth >= -Skin) solver.Add(incident, reference, outward, p + outward * (.5 * depth), depth);
        }
    }

    private static int Clip(ReadOnlySpan<Vector3D> src, Span<Vector3D> dst, Vector3D origin, Vector3D n, double limit)
    {
        if (src.IsEmpty) return 0;
        int count = 0;
        var a = src[^1];
        double da = DotProduct(a - origin, n) - limit;
        foreach (var b in src)
        {
            double db = DotProduct(b - origin, n) - limit;
            if ((da < 0 && db > 0) || (da > 0 && db < 0)) dst[count++] = a + (b - a) * (da / (da - db));
            if (db <= 0) dst[count++] = b;
            a = b;
            da = db;
        }
        return count;
    }

    private static Vector3D EdgePoint(BodyState a, BodyState b, Feature f)
    {
        static Vector3D Edge(BodyState body, int index, Vector3D toward)
        {
            var p = body.Position;
            for (int i = 0; i < 3; i++)
                if (i != index) p += body.Axes[i] * Math.CopySign(body.HalfAt(i), DotProduct(toward, body.Axes[i]));
            return p;
        }

        var p = Edge(a, f.A, -f.Normal);
        var q = Edge(b, f.B, f.Normal);
        var u = a.Axes[f.A];
        var v = b.Axes[f.B];
        double uv = DotProduct(u, v), du = DotProduct(q - p, u), dv = DotProduct(q - p, v);
        double x = Math.Clamp((du - uv * dv) / (1 - uv * uv), -a.HalfAt(f.A), a.HalfAt(f.A));
        double y = Math.Clamp(x * uv - dv, -b.HalfAt(f.B), b.HalfAt(f.B));
        x = Math.Clamp(du + uv * y, -a.HalfAt(f.A), a.HalfAt(f.A));
        return (p + u * x + q + v * y) * .5;
    }

    private static void Walls(BodyState a, PhysicsSolver solver)
    {
        if (a.Position.Y - a.Extent.Y <= -2.5 + Skin) Plane(Y, -2.5);
        // Keep the legacy upper bound on the centre, not on the top of the mesh.
        if (a.Position.Y >= 3 - Skin) solver.Add(a, null, -Y, a.Position, a.Position.Y - 3);
        if (a.Extent.X < 5 && Math.Abs(a.Position.X) + a.Extent.X >= 5 - Skin) Plane(a.Position.X > 0 ? -X : X, -5);
        if (a.Extent.Z < 4 && Math.Abs(a.Position.Z) + a.Extent.Z >= 4 - Skin) Plane(a.Position.Z > 0 ? -Z : Z, -4);

        void Plane(Vector3D n, double offset)
        {
            if (a.Round)
            {
                var p = a.Position - n * a.Radius;
                solver.Add(a, null, n, p, offset - DotProduct(p, n));
                return;
            }
            var x = a.Axes[0] * a.Half.X;
            var y = a.Axes[1] * a.Half.Y;
            var z = a.Axes[2] * a.Half.Z;
            for (int i = 0; i < 8; i++)
            {
                var p = a.Position + ((i & 1) == 0 ? x : -x) + ((i & 2) == 0 ? y : -y) + ((i & 4) == 0 ? z : -z);
                double depth = offset - DotProduct(p, n);
                if (depth >= -Skin) solver.Add(a, null, n, p, depth);
            }
        }
    }
}
